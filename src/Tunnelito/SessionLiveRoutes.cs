using System.Text.Json;
using System.IO;
using System.Text.Json.Nodes;

namespace Tunnelito;

public sealed partial class EngineSession
{
    public async Task<int?> ApplyLiveRoutes(Profile profile)
    {
        if(busy||!ProxyRunning||ActiveProfile?.Id!=profile.Id||liveRouteSets==null||activeSettings==null)return null;
        if(profile.Config!=ActiveProfile.Config||store.Settings.FallbackRoute!=activeSettings.FallbackRoute||store.Settings.RoutingPreset!=activeSettings.RoutingPreset||store.Settings.UseHttpsInspection!=activeSettings.UseHttpsInspection)return null;
        var old=SharedRouting.ForProfile(ActiveProfile,activeSettings);var next=SharedRouting.ForProfile(profile,store.Settings);
        if(!old.Where(r=>r.Zapret).SequenceEqual(next.Where(r=>r.Zapret)))return null;
        if(next.Any(r=>r.Kind is "process_name" or "process_path")&&!(JsonTools.Object(ActiveRuntimeConfig)["inbounds"] as JsonArray??[]).Any(i=>JsonTools.Text(i?["type"])=="tun"&&JsonTools.Text(i?["auto_route"])=="true"))return null;
        var content=liveRouteSets.Prepare(next,Mode==ConnectionMode.Combined);
        busy=true;Changed?.Invoke();
        try
        {
            // Validate every new match set in isolation before touching watched files.
            var validation=JsonTools.Object(ActiveRuntimeConfig);var staged=new List<string>();string checkFile=Path.Combine(store.Folder,Guid.NewGuid().ToString("N")+".live-check.json");
            try
            {
                foreach(var set in (validation["route"]?["rule_set"] as JsonArray??[]).OfType<JsonObject>())
                {
                    string path=JsonTools.Text(set["path"]);if(!content.TryGetValue(path,out var text))continue;
                    string stage=path+".check.json";File.WriteAllText(stage,text);staged.Add(stage);set["path"]=stage;
                }
                File.WriteAllText(checkFile,validation.ToJsonString());using var check=Create(Executable(profile),Arguments(profile,checkFile,true),profile.Core);Start(check);
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try{await check.WaitForExitAsync(deadline.Token);if(check.ExitCode!=0)throw new InvalidOperationException("Ядро отклонило новые правила. Текущее подключение сохранено.");}
                finally{if(!check.HasExited){check.Kill(true);await check.WaitForExitAsync();}}
            }
            finally{foreach(string file in staged.Append(checkFile))if(File.Exists(file))File.Delete(file);}
            using var monitor=new ConnectionMonitor();using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var rows=await monitor.Read(ActiveRuntimeConfig,ZapretRunning,ActiveZapretArguments,cancel.Token);
            if(HttpsInspector!=null)rows=HttpsInspector.Owners.Project(rows);
            string Winner(IReadOnlyList<QuickRoute> rules,ConnectionRow row)
            {
                var match=rules.FirstOrDefault(r=>(!r.Zapret||Mode==ConnectionMode.Combined)&&RuleMatching.Matches(new RouteRule{Kind=r.Kind,Value=r.Value},new(row.Application,row.Application,row.ProcessPath,row.Host,row.Address,row.Network,0)));
                return match==null?"source":match.Direct||match.Zapret?"direct":match.Outbound;
            }
            var affected=rows.Where(r=>Winner(old,r)!=Winner(next,r)).Select(r=>r.Id).ToHashSet(StringComparer.Ordinal);
            liveRouteSets.Update(next,Mode==ConnectionMode.Combined);HttpsInspector?.UpdateRoutes(next);
            await Task.Delay(750,cancel.Token);
            if(!ProxyRunning)throw new InvalidOperationException("Ядро остановилось во время применения правил.");
            // Include affected flows created while local files were being reloaded.
            var recent=await monitor.Read(ActiveRuntimeConfig,ZapretRunning,ActiveZapretArguments,cancel.Token);
            if(HttpsInspector!=null)recent=HttpsInspector.Owners.Project(recent);
            foreach(var row in recent.Where(r=>Winner(old,r)!=Winner(next,r)))affected.Add(row.Id);
            int closed=0;foreach(string id in affected)if(await monitor.Close(ActiveRuntimeConfig,id,cancel.Token))closed++;
            ActiveProfile=SharedRouting.Copy(profile);activeSettings=JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(store.Settings))!;
            log($"Правила обновлены без перезапуска VPN. Закрыто затронутых соединений: {closed}.");return closed;
        }
        catch{liveRouteSets.Update(old,Mode==ConnectionMode.Combined);HttpsInspector?.UpdateRoutes(old);throw;}
        finally{busy=false;Changed?.Invoke();}
    }
}
