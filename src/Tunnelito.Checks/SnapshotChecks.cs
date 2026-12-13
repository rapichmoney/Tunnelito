using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Tunnelito;

static class SnapshotChecks
{
    public static async Task Live()
    {
        var source=new Store();var temp=new Store(Path.Combine(Path.GetTempPath(),"Tunnelito-live-snapshot-"+Guid.NewGuid().ToString("N")));
        foreach(var pair in source.Settings.Engines)temp.Settings.Engines[pair.Key]=pair.Value;
        foreach(var core in new[]{"sing-box","Xray"})
        {
            var p=source.Profiles.FirstOrDefault(p=>p.Id==source.Settings.LastConnectedProfileId&&p.Core==core&&ServerPicker.Eligible(p))??source.Profiles.FirstOrDefault(p=>p.Core==core&&ServerPicker.Eligible(p));
            if(p!=null){var copy=SharedRouting.Copy(p);copy.Name=core+" live fixture";temp.Profiles.Add(copy);}
        }
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var results=await ServerPicker.MeasureProfiles(temp,temp.Profiles,r=>Console.WriteLine(r.Profile.Core+": "+r.Result+"\n"+r.Snapshot?.Details),timeout.Token);
        Console.WriteLine("Probe configs left: "+Directory.EnumerateFiles(temp.Folder,"*.probe.json").Count());
        if(results.Any(r=>r.Milliseconds==null))throw new Exception("A live server did not pass all control sites");
        var refused=ImportParser.Parse("vless://00000000-0000-0000-0000-000000000001@127.0.0.1:9?security=none#Refused").Profile;
        temp.Profiles.Add(refused);
        var failed=await ServerPicker.MeasureProfiles(temp,[refused],_=>{},timeout.Token);
        if(failed[0].Milliseconds!=null)throw new Exception("Unreachable server accepted");
        Console.WriteLine("PASS real core rejects an unreachable server");
        using var cancel=new CancellationTokenSource(100);bool cancelled=false;
        try{await ServerPicker.MeasureProfiles(temp,[temp.Profiles[0]],_=>{},cancel.Token);}catch(OperationCanceledException){cancelled=true;}
        if(!cancelled||Directory.EnumerateFiles(temp.Folder,"*.probe.json").Any())throw new Exception("Probe cancellation cleanup failed");
        Console.WriteLine("PASS real probe cancellation removes its configuration");
    }
    public static async Task Run(Action<bool,string> check)
    {
        using(var limited=new System.Net.Http.HttpResponseMessage((System.Net.HttpStatusCode)429))
        {
            var now=DateTimeOffset.UtcNow;limited.Headers.RetryAfter=new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            check(ProbeRequestBudget.RetryAt(limited,now)==now.AddSeconds(120),"Probe cooldown respects Retry-After seconds");
            check(ProbeRequestBudget.RetryAt(limited,now,"{\"retry_after\":3600}")==now.AddHours(1),"Probe cooldown reads Discord JSON retry_after");
        }
        string? previousFolder=Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR",Path.Combine(Path.GetTempPath(),"Tunnelito-budget-QA-"+Guid.NewGuid().ToString("N")));
            ProbeRequestBudget.Block("rate-fixture.example.test",DateTimeOffset.UtcNow.AddMinutes(5));bool blocked=false;
            try{using var slot=await ProbeRequestBudget.Enter("rate-fixture.example.test",CancellationToken.None);}catch(ProbeRateLimitException){blocked=true;}
            check(blocked&&File.Exists(Path.Combine(UserData.Folder,"probe-rate-limits.json")),"Rate cooldown is persisted and stops a following probe before network I/O");
        }
        finally{Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR",previousFolder);}
        check(ConnectionSnapshots.ValidBody("User-agent: *\nDisallow: /api/",200,"@discord-web"),"Discord check validates its HTTPS resource without using the API");
        check(new ConnectionSnapshot{Sites=[new("a",2,1,""),new("b",2,1,""),new("c",2,1,""),new("Discord HTTPS",1,1,"",null,1),new("d",2,1,""),new("e",2,1,"")]}.Passed,"Discord needs one real request rather than duplicate API samples");
        var snapshot=new ConnectionSnapshot{Sites=[new("a",2,100,"",20),new("b",2,150,"",30),new("c",2,200,"",40),new("Discord API",2,150,""),new("Telegram Web",2,150,""),new("Steam API",2,150,"")]};
        check(snapshot.Passed&&snapshot.Milliseconds==150,"HTTPS snapshot requires every site and uses median delay");
        check(snapshot.AverageMilliseconds==150&&snapshot.Summary=="Проверен 6:6 · 150 мс","Compact snapshot shows mean of six successful sites");
        snapshot.Sites[2]=new("c",1,20,"timeout");
        check(!snapshot.Passed&&snapshot.Milliseconds==null&&snapshot.PassedSites==5,"Partial site success never qualifies for automatic selection");
        check(snapshot.AverageMilliseconds==140&&snapshot.Summary=="Нестабильно 5:6 · 140 мс","Failed site is excluded from displayed mean without treating failure as zero");
        check(new ConnectionSnapshot().AverageMilliseconds==null&&new ConnectionSnapshot().Summary=="Недоступен 0:6","No successful samples do not invent a delay");
        var orderedProfiles=new[]{new Profile{Id="missing"},new Profile{Id="slow"},new Profile{Id="fast"},new Profile{Id="negative"}};
        var delays=new Dictionary<string,long?>{{"slow",432},{"fast",316},{"missing",null},{"negative",-1}};
        check(ServerLatencyOrder.Sort(orderedProfiles,delays).Select(p=>p.Id).SequenceEqual(new[]{"fast","slow","missing","negative"}),"Latency sorting places the fastest first and missing results last");
        check(ServerLatencyOrder.Sort(orderedProfiles,delays,true).Select(p=>p.Id).SequenceEqual(new[]{"slow","fast","missing","negative"}),"Descending latency sorting still places missing results last");
        check(ConnectionSnapshots.ValidBody("{\"url\":\"wss://gateway.discord.gg\"}",200,"@discord")&&!ConnectionSnapshots.ValidBody("{\"url\":\"wss://other.example\"}",200,"@discord"),"Discord probe verifies the gateway response rather than any HTTP 200");
        check(ConnectionSnapshots.ValidBody("<html><title>Telegram Web</title><script src='app.js'></script>",200,"@telegram")&&!ConnectionSnapshots.ValidBody("<html>Blocked</html>",200,"@telegram"),"Telegram probe rejects an unrelated success page");
        check(ConnectionSnapshots.ValidBody("{\"servertime\":123,\"servertimestring\":\"test\"}",200,"@steam")&&!ConnectionSnapshots.ValidBody("{\"error\":\"blocked\"}",200,"@steam"),"Steam probe validates server info without credentials");
        check(!ConnectionSnapshots.ValidBody("{\"servertime\":{},\"servertimestring\":\"test\"}",200,"@steam"),"Malformed Steam response is rejected without throwing");
        var incomplete=new ConnectionSnapshot{Sites=[new("a",2,1,""),new("b",2,1,""),new("c",2,1,"")]};
        check(!incomplete.Passed&&incomplete.Milliseconds==null,"Old three-site snapshot cannot qualify as a service-verified server");
        snapshot.CheckedUtc=DateTimeOffset.UtcNow.AddMinutes(-11);check(!snapshot.Fresh,"Snapshot expires after ten minutes");
        snapshot.CheckedUtc=DateTimeOffset.UtcNow.AddMinutes(1);check(!snapshot.Fresh,"Future snapshot timestamp is not trusted");
        var p=new Profile{Core="Xray",Config="""{"inbounds":[{"protocol":"tun","port":123}],"routing":{"rules":[{"outboundTag":"direct"}]},"api":{},"outbounds":[{"protocol":"vless","tag":"proxy","settings":{"vnext":[{"address":"example.com","port":443,"users":[{"id":"00000000-0000-0000-0000-000000000001"}]}]},"streamSettings":{"network":"ws","security":"tls"}},{"protocol":"freedom","tag":"direct"}]}"""};
        check(ServerPicker.Compatible(p,new Preferences())&&!ServerPicker.Compatible(p,new Preferences{Connection=new(true,true,2080)})&&(ServerPicker.Compatible(p,new Preferences{HttpsInspection=true})==!BuildEdition.Developer),"Automatic selection excludes Xray when TUN or HTTPS inspection is required");
        string original=p.Config;var config=ServerPicker.TestConfig(p,32080);
        check(config["inbounds"]!.AsArray().Count==1&&config["inbounds"]![0]!["protocol"]!.ToString()=="http"&&config["routing"]==null&&config["api"]==null,"Xray probe discards original listeners routing and API");
        check(config["outbounds"]!.AsArray().Count==1&&config["outbounds"]![0]!["protocol"]!.ToString()=="vless"&&p.Config==original,"Xray probe retains transport without mutating profile");
        var folder=Path.Combine(Path.GetTempPath(),"Tunnelito-snapshot-check-"+Guid.NewGuid().ToString("N"));var store=new Store(folder);store.Profiles.Add(p);
        ConnectionSnapshots.Save(store,p,snapshot);check(ConnectionSnapshots.Get(store,p)?.PassedSites==5,"Snapshot survives disk reload");
        p.Config+=" ";check(ConnectionSnapshots.Get(store,p)==null,"Config change invalidates cached snapshot");p.Config=original;
        store.Settings.Engines[p.Core]="changed.exe";check(ConnectionSnapshots.Get(store,p)==null,"Core change invalidates cached snapshot");
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int targetPort=((IPEndPoint)listener.LocalEndpoint).Port;
        var closed=new TcpListener(IPAddress.Loopback,0);closed.Start();int closedPort=((IPEndPoint)closed.LocalEndpoint).Port;closed.Stop();
        bool failed=false;try{await ConnectionSnapshots.Request(new Uri("http://127.0.0.1:"+closedPort),new Uri("https://127.0.0.1:"+targetPort),200,"ok",CancellationToken.None);}catch(System.Net.Http.HttpRequestException){failed=true;}
        check(failed&&!listener.Pending(),"HTTPS probe has no direct fallback when its proxy is unavailable");listener.Stop();
        using var cancel=new CancellationTokenSource();cancel.Cancel();bool cancelled=false;
        try{await ConnectionSnapshots.Probe(new Uri("http://127.0.0.1:"+closedPort),cancel.Token);}catch(OperationCanceledException){cancelled=true;}
        check(cancelled,"Cancellation propagates instead of reporting failed sites");
        using var refusedCancel=new CancellationTokenSource(TimeSpan.FromSeconds(5));var results=await ServerPicker.MeasureProfiles(store,[p],_=>{},refusedCancel.Token);
        check(results.Count==1&&results[0].Milliseconds==null&&!Directory.EnumerateFiles(folder,"*.probe.json").Any(),"Missing core reports failure without temporary configuration leaks");
    }
}
