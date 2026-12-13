using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Tunnelito;

public record ServerScore(Profile Profile, long? Milliseconds, string Result)
{
    public ConnectionSnapshot? Snapshot { get; init; }
}

public static class ServerPicker
{
    static readonly SemaphoreSlim ProbeSlots=new(2);
    public static Profile? Best(IEnumerable<ServerScore> results) => results.Where(x => x.Milliseconds.HasValue).OrderByDescending(x=>x.Snapshot?.PassedSites??0).ThenBy(x => x.Milliseconds).ThenBy(x => x.Profile.Id, StringComparer.Ordinal).FirstOrDefault()?.Profile;
    public static JsonObject TestConfig(Profile p, int port)
    {
        if (p.Core == "Xray")
        {
            var raw = JsonTools.Object(p.Config);
            var remote = raw["outbounds"]?.AsArray().OfType<JsonObject>().Where(o => JsonTools.Text(o["protocol"]) is not ("freedom" or "blackhole" or "dns" or "loopback")).ToArray() ?? [];
            if (remote.Length != 1) throw new InvalidOperationException("Для проверки Xray нужен один удалённый выход.");
            // Discard local listeners, routing, API and policy; retain the selected transport only.
            return new JsonObject { ["log"] = new JsonObject { ["loglevel"] = "error" },
                ["inbounds"] = new JsonArray(new JsonObject { ["listen"] = "127.0.0.1", ["port"] = port, ["protocol"] = "http", ["settings"] = new JsonObject() }),
                ["outbounds"] = new JsonArray(remote[0].DeepClone()) };
        }
        if (!p.Managed && p.Core == "sing-box")
        {
            var raw = JsonTools.Object(p.Config);
            var servers = raw["outbounds"]?.AsArray().OfType<JsonObject>().Where(o => o.ContainsKey("server") && o.ContainsKey("server_port")).ToArray() ?? [];
            if (servers.Length != 1 || string.IsNullOrEmpty(JsonTools.Text(servers[0]["tag"]))) throw new InvalidOperationException("Для проверки JSON нужен один явно заданный удалённый сервер с тегом.");
            raw["inbounds"] = new JsonArray(new JsonObject { ["type"] = "mixed", ["listen"] = "127.0.0.1", ["listen_port"] = port });
            var resolver = raw["route"]?["default_domain_resolver"]?.DeepClone();
            raw["route"] = new JsonObject { ["final"] = JsonTools.Text(servers[0]["tag"]), ["auto_detect_interface"] = true };
            if (resolver != null) raw["route"]!["default_domain_resolver"] = resolver;
            raw.Remove("experimental"); raw["log"] = new JsonObject { ["level"] = "error" };
            return raw;
        }
        var copy = System.Text.Json.JsonSerializer.Deserialize<Profile>(System.Text.Json.JsonSerializer.Serialize(p))!;
        if (!p.Managed || p.Core != "sing-box") throw new InvalidOperationException("Автовыбор поддерживает профили sing-box из ссылок. Ручные JSON не тестируются автоматически, чтобы не менять их маршруты.");
        copy.Tun = false; copy.SystemProxy = false; copy.LocalPort = port;
        var root = JsonTools.Object(JsonTools.Build(copy));
        var outbound = root["outbounds"]?.AsArray();
        if (outbound?.Count != 1 || JsonTools.Text(outbound[0]?["type"]) is "direct" or "selector" or "urltest") throw new InvalidOperationException("Нужен один удалённый сервер в профиле.");
        return root;
    }
    public static bool Eligible(Profile p)
    {
        if (p.Core is not ("sing-box" or "Xray") || !p.AutoCandidate) return false;
        try { _ = TestConfig(p, 32080); return true; } catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException) { return false; }
    }
    public static bool Compatible(Profile profile,Preferences settings)=>Eligible(profile)&&(profile.Core=="sing-box"||settings.Connection?.Tun!=true&&!settings.UseHttpsInspection);
    public static async Task<List<ServerScore>> Measure(Store store, Action<string> log, CancellationToken cancellation)
    {
        var candidates = store.Profiles.Where(p=>Compatible(p,store.Settings)).ToArray();
        if (candidates.Length == 0) throw new InvalidOperationException("Нет подходящих серверов sing-box или Xray с одним удалённым выходом.");
        return await MeasureProfiles(store, candidates, score => log($"Проверка / {score.Profile.Name}: {score.Result}"), cancellation, useCache:true);
    }
    public static async Task<List<ServerScore>> MeasureProfiles(Store store, IEnumerable<Profile> profiles, Action<ServerScore> completed, CancellationToken cancellation, bool useCache=false)
    {
        var targets=profiles.Where(p=>p.Core!="zapret").Select(SharedRouting.Copy).ToArray();
        if(targets.Length==0)throw new InvalidOperationException("Нет серверов для проверки в выбранном фильтре.");
        if(targets.Length>256)throw new InvalidOperationException("За одну проверку можно проверить до 256 серверов.");
        var results=new System.Collections.Concurrent.ConcurrentBag<ServerScore>();
        var gate=ProbeSlots;
        await Task.WhenAll(targets.Select(async p=>
        {
            await gate.WaitAsync(cancellation);
            try
            {
                var cached=ConnectionSnapshots.Get(store,p);
                var score=useCache && cached?.Fresh==true ? new ServerScore(p,cached.Milliseconds,cached.Summary){Snapshot=cached} : await MeasureOne(store,p,cancellation);
                if(score.Snapshot!=null)ConnectionSnapshots.Save(store,p,score.Snapshot);
                results.Add(score);completed(score);
            }
            finally{gate.Release();}
        }));
        return results.OrderByDescending(x=>x.Snapshot?.PassedSites??0).ThenBy(x=>x.Milliseconds??long.MaxValue).ToList();
    }
    static async Task<ServerScore> MeasureOne(Store store, Profile p, CancellationToken cancellation)
    {
        Process? process=null;
        var file=Path.Combine(store.Folder,Guid.NewGuid().ToString("N")+".probe.json");
        try
        {
            var exe=store.Settings.Engines.GetValueOrDefault(p.Core,p.Executable);
            if(!File.Exists(exe))throw new InvalidOperationException("Ядро не установлено");
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
            var config=TestConfig(p,port);
            var network=DirectNetwork.Interface();
            if(p.Core=="sing-box")foreach(var outbound in config["outbounds"]!.AsArray().OfType<JsonObject>().Where(o=>o.ContainsKey("server")))outbound["bind_interface"]=network.Name;
            // Xray's outbound socket must not re-enter the active TUN.
            else foreach(var outbound in config["outbounds"]!.AsArray().OfType<JsonObject>())
            {
                var stream=outbound["streamSettings"] as JsonObject;
                if(stream==null){stream=new JsonObject();outbound["streamSettings"]=stream;}
                var socket=stream["sockopt"] as JsonObject;
                if(socket==null){socket=new JsonObject();stream["sockopt"]=socket;}
                socket["interface"]=network.Name;
            }
            File.WriteAllText(file,config.ToJsonString(JsonTools.Options));
            var info=new ProcessStartInfo(Path.GetFullPath(exe)){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(Path.GetFullPath(exe))!,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var arg in p.Core=="Xray"?new[]{"run","-config",file}:new[]{"run","-c",file})info.ArgumentList.Add(arg);
            process=new Process{StartInfo=info};
            process.OutputDataReceived+=(_,_)=>{};process.ErrorDataReceived+=(_,_)=>{};
            process.Start();CoreLifetime.Attach(process);process.BeginOutputReadLine();process.BeginErrorReadLine();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(TimeSpan.FromSeconds(40));
            using(var ready=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
            {
                ready.CancelAfter(TimeSpan.FromSeconds(8));
                while(true)
                {
                    if(process.HasExited)throw new InvalidOperationException("Ядро отклонило тестовую конфигурацию");
                    try{await Diagnostics.Tcp("127.0.0.1",port,ready.Token);break;}catch(SocketException){await Task.Delay(100,ready.Token);}
                }
            }
            var snapshot=await ConnectionSnapshots.Probe(new Uri($"http://127.0.0.1:{port}"),timeout.Token);
            return new(p,snapshot.Milliseconds,snapshot.Summary){Snapshot=snapshot};
        }
        catch(Exception ex) when(!cancellation.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            var snapshot=new ConnectionSnapshot{Error=p.Core is not ("sing-box" or "Xray")?"Это ядро пока не поддерживает проверку":ex is OperationCanceledException?"Тайм-аут проверки":ex is InvalidOperationException?ex.Message:"Ошибка запуска или соединения"};
            return new(p,null,snapshot.Summary){Snapshot=snapshot};
        }
        finally
        {
            if(process!=null){try{if(!process.HasExited){process.Kill(true);await process.WaitForExitAsync();}}catch(InvalidOperationException){}process.Dispose();}
            if(File.Exists(file))File.Delete(file);
        }
    }
}
