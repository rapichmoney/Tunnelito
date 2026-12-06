using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tunnelito;

public static class KillSwitchBootstrap
{
    public static async Task Prepare(string folder,Profile profile)
    {
        string file=Path.Combine(folder,"kill-switch-bootstrap.json");var cache=Read(file);
        foreach(string host in JsonTools.Endpoints(profile).Select(e=>e.Host).Distinct())
        {
            if(IPAddress.TryParse(host,out _))continue;
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var addresses=await Dns.GetHostAddressesAsync(host,timeout.Token);
                var address=addresses.FirstOrDefault(a=>a.AddressFamily==AddressFamily.InterNetwork&&!Fake(a))??addresses.FirstOrDefault(a=>!Fake(a));
                if(address==null)throw new IOException("DNS вернул только fake-IP адреса.");cache[host]=address.ToString();
            }
            catch(Exception ex) when(ex is SocketException or OperationCanceledException or IOException)
            {
                if(!cache.TryGetValue(host,out var saved)||!IPAddress.TryParse(saved,out _))throw new InvalidOperationException("Не удалось определить адрес VPN для kill switch. Сними блокировку и повтори подключение.",ex);
            }
        }
        File.WriteAllText(file+".tmp",JsonSerializer.Serialize(cache));File.Move(file+".tmp",file,true);
    }
    static bool Fake(IPAddress ip){var bytes=ip.GetAddressBytes();return bytes.Length==4&&bytes[0]==198&&bytes[1] is 18 or 19;}
    static Dictionary<string,string> Read(string file)
    {
        try{return File.Exists(file)?JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(file))??[]:[];}catch(Exception ex)when(ex is IOException or JsonException){return [];}
    }
    public static string Pin(string folder,string config)
    {
        var cache=Read(Path.Combine(folder,"kill-switch-bootstrap.json"));var root=JsonTools.Object(config);
        foreach(var outbound in (root["outbounds"] as JsonArray??[]).OfType<JsonObject>())
        {
            string host=JsonTools.Text(outbound["server"]);if(host.Length==0||IPAddress.TryParse(host,out _)||!cache.TryGetValue(host,out var ip))continue;
            if(outbound["tls"] is JsonObject tls&&JsonTools.Text(tls["enabled"])=="true"&&JsonTools.Text(tls["server_name"]).Length==0)tls["server_name"]=host;
            if(outbound["transport"] is JsonObject transport&&JsonTools.Text(transport["type"])=="ws")
            {
                var headers=transport["headers"] as JsonObject??new();transport["headers"]??=headers;if(!headers.Any(p=>p.Key.Equals("Host",StringComparison.OrdinalIgnoreCase)))headers["Host"]=host;
            }
            outbound["server"]=ip;
        }
        return root.ToJsonString(JsonTools.Options);
    }
}
