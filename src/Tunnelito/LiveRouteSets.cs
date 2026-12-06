using System.IO;
using System.Text.Json.Nodes;

namespace Tunnelito;

// Match sets are disjoint: each route excludes every higher-priority matcher.
// This preserves first-match semantics even though local sets are grouped by outbound.
public sealed class LiveRouteSets:IDisposable
{
    readonly string folder;
    readonly Dictionary<string,string> files=new(StringComparer.Ordinal);
    readonly string baseline;
    readonly object gate=new();
    readonly Timer timer;
    QuickRoute[] current=[];bool zapretEnabled;bool disposed;
    string ownerFingerprint="";
    public string Config {get;}
    public static LiveRouteSets Create(string config,string folder,IReadOnlyList<QuickRoute> entries,bool zapret)
    {
        var root=JsonTools.Object(config);var rules=root["route"]?["rules"] as JsonArray;
        if(rules!=null)
        {
            int leading=rules.TakeWhile(n=>JsonTools.Text(n?["action"]) is "sniff" or "hijack-dns" or "resolve").Count();
            int count=entries.Count(r=>!r.Zapret||zapret);for(int i=0;i<count;i++)rules.RemoveAt(leading);
        }
        var outbounds=root["outbounds"]!.AsArray();
        if(!outbounds.Any(o=>JsonTools.Text(o?["type"])=="direct"&&JsonTools.Text(o?["detour"]).Length==0))
        {
            string tag="tunnelito-live-direct";while(outbounds.Any(o=>JsonTools.Text(o?["tag"])==tag))tag+="-1";
            outbounds.Add(new JsonObject{["type"]="direct",["tag"]=tag});
        }
        var result=new LiveRouteSets(root.ToJsonString(),folder);
        try{result.Update(entries,zapret);return result;}catch{result.Dispose();throw;}
    }
    public LiveRouteSets(string config,string folder)
    {
        this.folder=Path.Combine(folder,"live-routes",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(this.folder);
        baseline=config;var root=JsonTools.Object(config);var route=root["route"] as JsonObject??new();root["route"]??=route;
        var existing=route["rules"] as JsonArray??[];
        var outbounds=(root["outbounds"] as JsonArray??[]).OfType<JsonObject>().Where(o=>JsonTools.Text(o["type"]) is not ("block" or "dns" or "reject")).Select(o=>JsonTools.Text(o["tag"])).Where(t=>t.Length>0).Distinct().ToArray();
        var sets=route["rule_set"] as JsonArray??[];route["rule_set"]??=sets;
        var rules=new JsonArray();int leading=existing.TakeWhile(n=>JsonTools.Text(n?["action"]) is "sniff" or "hijack-dns" or "resolve").Count();
        foreach(var item in existing.Take(leading))rules.Add(item?.DeepClone());
        foreach(string tag in outbounds)
        {
            string name="tunnelito-live-"+files.Count;
            if(sets.Any(s=>JsonTools.Text(s?["tag"])==name))throw new InvalidDataException("Конфликт имён набора правил.");
            string path=Path.Combine(this.folder,files.Count+".json");files.Add(tag,path);Write(path,[]);
            sets.Add(new JsonObject{["type"]="local",["tag"]=name,["format"]="source",["path"]=path});
            rules.Add(new JsonObject{["rule_set"]=new JsonArray(name),["action"]="route",["outbound"]=tag});
        }
        foreach(var item in existing.Skip(leading))rules.Add(item?.DeepClone());route["rules"]=rules;Config=root.ToJsonString(JsonTools.Options);
        timer=new Timer(_=>{lock(gate){if(disposed||!current.Any(r=>r.Kind is "process_name" or "process_path"))return;try{var owners=UdpProcessRoutes.ReadOwners();string key=string.Join('|',owners.Select(o=>$"{o.Port}:{o.Pid}:{o.Path}"));if(key==ownerFingerprint)return;Commit(Prepare(current,zapretEnabled,owners));ownerFingerprint=key;}catch(IOException){}catch(UnauthorizedAccessException){}}},null,2000,2000);
    }
    public Dictionary<string,string> Prepare(IReadOnlyList<QuickRoute> entries,bool zapret,IReadOnlyList<UdpProcessRoutes.Owner>? owners=null)
    {
        // Reuse the normal compiler for validation and outbound resolution.
        var original=JsonTools.Object(baseline);var source=original["route"]?["rules"] as JsonArray??[];
        int leading=source.TakeWhile(n=>JsonTools.Text(n?["action"]) is "sniff" or "hijack-dns" or "resolve").Count();
        var compiled=JsonTools.Object(QuickRouting.Apply(baseline,"sing-box",entries,zapret));
        var quick=(compiled["route"]?["rules"] as JsonArray??[]).Skip(leading).Take(entries.Count(r=>!r.Zapret||zapret)).OfType<JsonObject>().ToArray();
        var grouped=files.Keys.ToDictionary(t=>t,_=>new JsonArray());var earlier=new List<(string Tag,JsonObject Match)>();
        owners??=entries.Any(r=>r.Kind is "process_name" or "process_path")?UdpProcessRoutes.ReadOwners():[];
        foreach(var rule in quick)
        {
            string tag=JsonTools.Text(rule["outbound"]);if(!grouped.ContainsKey(tag))throw new InvalidOperationException("Для нового выхода требуется переподключение VPN.");
            var matcher=(JsonObject)rule.DeepClone();matcher.Remove("action");matcher.Remove("outbound");
            if(matcher.ContainsKey("process_path")||matcher.ContainsKey("process_name"))
            {
                string[] Values(string key)=>(matcher[key] as JsonArray??[]).Select(JsonTools.Text).ToArray();
                int[] ports=UdpProcessRoutes.SelectPorts(owners,Values("process_path"),Values("process_name"));
                var inbound=(original["inbounds"] as JsonArray??[]).Where(i=>JsonTools.Text(i?["type"])=="tun").Select(i=>JsonTools.Text(i?["tag"])).Where(t=>t.Length>0).ToArray();
                if(ports.Length>0&&inbound.Length>0)
                    matcher=new JsonObject{["type"]="logical",["mode"]="or",["rules"]=new JsonArray(matcher,new JsonObject{["type"]="logical",["mode"]="and",["rules"]=new JsonArray(new JsonObject{["network"]="udp",["source_port"]=new JsonArray(ports.Select(p=>(JsonNode?)JsonValue.Create(p)).ToArray())},new JsonObject{["process_path_regex"]=new JsonArray(".+"),["invert"]=true})})};
            }
            var conditions=new JsonArray(matcher.DeepClone());
            foreach(var prior in earlier.Where(p=>p.Tag!=tag)){var inverted=(JsonObject)prior.Match.DeepClone();inverted["invert"]=true;conditions.Add(inverted);}
            grouped[tag].Add(conditions.Count==1?matcher.DeepClone():new JsonObject{["type"]="logical",["mode"]="and",["rules"]=conditions});earlier.Add((tag,matcher));
        }
        return grouped.ToDictionary(pair=>files[pair.Key],pair=>new JsonObject{["version"]=3,["rules"]=pair.Value}.ToJsonString());
    }
    public Dictionary<string,string> Snapshot()=>files.Values.ToDictionary(p=>p,File.ReadAllText);
    public void Update(IReadOnlyList<QuickRoute> entries,bool zapret)
    {
        lock(gate){var text=Prepare(entries,zapret);Commit(text);current=entries.ToArray();zapretEnabled=zapret;}
    }
    public void Dispose(){lock(gate){disposed=true;timer.Dispose();}}
    public static void Commit(IReadOnlyDictionary<string,string> content)
    {
        foreach(var pair in content)Write(pair.Key,pair.Value);
    }
    static void Write(string file,JsonArray rules)=>Write(file,new JsonObject{["version"]=3,["rules"]=rules}.ToJsonString());
    static void Write(string file,string text){if(File.Exists(file)&&File.ReadAllText(file)==text)return;File.WriteAllText(file+".tmp",text);File.Move(file+".tmp",file,true);}
}
