using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tunnelito;

public sealed record SiteProbe(string Host, int Successful, long? Milliseconds, string Error, long? Spread = null, int Attempts = 2);
public sealed class ConnectionSnapshot
{
    public DateTimeOffset CheckedUtc {get;set;}=DateTimeOffset.UtcNow;
    public string Fingerprint {get;set;}="";
    public List<SiteProbe> Sites {get;set;}=[];
    public string Error {get;set;}="";
    public int PassedSites=>Sites.Count(x=>x.Successful==x.Attempts&&x.Attempts>0);
    public int TotalSites=>6;
    public bool Passed=>Sites.Count==TotalSites&&PassedSites==TotalSites;
    public bool Fresh=>DateTimeOffset.UtcNow-CheckedUtc<TimeSpan.FromMinutes(10) && CheckedUtc<=DateTimeOffset.UtcNow;
    public long? Milliseconds=>Passed?Median(Sites.Where(x=>x.Milliseconds.HasValue).Select(x=>x.Milliseconds!.Value)):null;
    public long? AverageMilliseconds
    {
        get { var values=Sites.Where(x=>x.Successful==x.Attempts&&x.Attempts>0&&x.Milliseconds.HasValue).Select(x=>(double)x.Milliseconds!.Value).ToArray();return values.Length>0?(long)Math.Round(values.Average(),MidpointRounding.AwayFromZero):null; }
    }
    public string Summary=>Error.Length>0?Error: $"{(Passed?"Проверен":PassedSites==0?"Недоступен":"Нестабильно")} {PassedSites}:{TotalSites}"+(AverageMilliseconds is long ms?$" · {ms} мс":"");
    public string Details=>Summary+"\n"+CheckedUtc.ToLocalTime().ToString("dd.MM HH:mm:ss")+"\n"+string.Join("\n",Sites.Select(x=>$"{x.Host}: {x.Successful}/{x.Attempts} · "+(x.Milliseconds is long ms?$"{ms} мс":x.Error)+(x.Spread is long spread?$" · разброс {spread} мс":"")));
    public static long Median(IEnumerable<long> values){var a=values.Order().ToArray();return a.Length==0?0:(a[(a.Length-1)/2]+a[a.Length/2])/2;}
}
public static class ConnectionSnapshots
{
    static readonly object Sync=new();
    static readonly (string Url,int Status,string Body)[] Targets=[
        ("https://www.gstatic.com/generate_204",204,""),
        ("https://www.apple.com/library/test/success.html",200,"<HTML><HEAD><TITLE>Success</TITLE></HEAD><BODY>Success</BODY></HTML>"),
        ("https://www.cloudflare.com/cdn-cgi/trace",200,"ip="),
        ("https://discord.com/robots.txt",200,"@discord-web"),
        ("https://web.telegram.org/k/",200,"@telegram"),
        ("https://api.steampowered.com/ISteamWebAPIUtil/GetServerInfo/v1/",200,"@steam")];
    static string Fingerprint(Store store,Profile p)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("https-snapshot-v4-rate-safe|"+p.Core+"|"+p.Config+"|"+p.Dns+"|"+p.Managed+"|"+store.Settings.Engines.GetValueOrDefault(p.Core,p.Executable))));
    static string FileName(Store store)=>Path.Combine(store.Folder,"connection-snapshots.json");
    static Dictionary<string,ConnectionSnapshot> Read(Store store)
    {
        try{return File.Exists(FileName(store))?JsonSerializer.Deserialize<Dictionary<string,ConnectionSnapshot>>(File.ReadAllText(FileName(store)))??[]:[];}
        catch(Exception ex) when(ex is IOException or JsonException){return [];}
    }
    public static ConnectionSnapshot? Get(Store store,Profile p)
    {
        lock(Sync){var value=Read(store).GetValueOrDefault(p.Id);return value?.Fingerprint==Fingerprint(store,p)?value:null;}
    }
    public static void Save(Store store,Profile p,ConnectionSnapshot snapshot)
    {
        lock(Sync)
        {
            snapshot.Fingerprint=Fingerprint(store,p);var all=Read(store);all[p.Id]=snapshot;
            var ids=store.Profiles.Select(x=>x.Id).ToHashSet();foreach(var id in all.Keys.Where(id=>!ids.Contains(id)).ToArray())all.Remove(id);
            var path=FileName(store);File.WriteAllText(path+".tmp",JsonSerializer.Serialize(all,JsonTools.Options));File.Move(path+".tmp",path,true);
        }
    }
    public static async Task<ConnectionSnapshot> Probe(Uri proxy,CancellationToken cancellation)
    {
        var snapshot=new ConnectionSnapshot();
        var sites=await Task.WhenAll(Targets.Select(async target=>
        {
            var samples=new List<long>();string error="";
            int attempts=target.Body=="@discord-web"?1:2;
            for(int i=0;i<attempts;i++)
            {
                try{samples.Add(await Request(proxy,new Uri(target.Url),target.Status,target.Body,cancellation));}
                catch(ProbeRateLimitException ex){error=ex.Message;break;}
                catch(Exception ex) when(!cancellation.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException or InvalidDataException)
                {error=ex is OperationCanceledException?"Тайм-аут":ex is InvalidDataException?ex.Message:"Ошибка HTTPS";break;}
            }
            return new SiteProbe(TargetName(new Uri(target.Url)),samples.Count,samples.Count>0?ConnectionSnapshot.Median(samples):null,error,samples.Count==2?samples.Max()-samples.Min():null,attempts);
        }));
        snapshot.Sites=sites.ToList();snapshot.CheckedUtc=DateTimeOffset.UtcNow;return snapshot;
    }
    static string TargetName(Uri target)=>target.Host switch
    {
        "discord.com"=>"Discord HTTPS", "web.telegram.org"=>"Telegram Web", "api.steampowered.com"=>"Steam API", var host=>host
    };
    public static bool ValidBody(string text,int status,string expected)
    {
        if(status==204)return text.Length==0;
        if(expected=="ip=")return text.Split('\n').Any(x=>x.StartsWith("ip="))&&text.Split('\n').Any(x=>x.StartsWith("h="));
        if(expected=="@discord-web")return text.Contains("User-agent:",StringComparison.OrdinalIgnoreCase)&&!text.Contains("<html",StringComparison.OrdinalIgnoreCase);
        if(expected=="@telegram")return text.Contains("<title>Telegram Web",StringComparison.OrdinalIgnoreCase)&&text.Contains("<script",StringComparison.OrdinalIgnoreCase);
        if(expected is "@discord" or "@steam")
        {
            try
            {
                using var json=JsonDocument.Parse(text);var root=json.RootElement;
                if(root.ValueKind!=JsonValueKind.Object)return false;
                if(expected=="@discord")return root.TryGetProperty("url",out var url)&&url.ValueKind==JsonValueKind.String&&Uri.TryCreate(url.GetString(),UriKind.Absolute,out var gateway)&&gateway.Scheme=="wss"&&gateway.Host=="gateway.discord.gg";
                return root.TryGetProperty("servertime",out var time)&&time.ValueKind==JsonValueKind.Number&&time.TryGetInt64(out var seconds)&&seconds>0&&root.TryGetProperty("servertimestring",out var label)&&label.ValueKind==JsonValueKind.String;
            }
            catch(JsonException){return false;}
        }
        return text.Trim()==expected;
    }
    public static async Task<long> Request(Uri proxy,Uri target,int expectedStatus,string expectedBody,CancellationToken cancellation)
    {
        if(target.Scheme!="https"||target.UserInfo.Length!=0)throw new InvalidDataException("Нужен HTTPS-адрес");
        using var slot=await ProbeRequestBudget.Enter(target.IdnHost,cancellation);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var handler=new SocketsHttpHandler{UseProxy=true,Proxy=new WebProxy(proxy),AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(5)};
        using var client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Get,target);request.Headers.CacheControl=new(){NoCache=true,NoStore=true};
        var watch=Stopwatch.StartNew();using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        if(response.StatusCode==HttpStatusCode.TooManyRequests)
        {
            var now=DateTimeOffset.UtcNow;var until=ProbeRequestBudget.RetryAt(response,now);ProbeRequestBudget.Block(target.IdnHost,until);
            try
            {
                using var limited=await response.Content.ReadAsStreamAsync(timeout.Token);var bytes=new byte[4096];int used=0;
                while(used<bytes.Length){int read=await limited.ReadAsync(bytes.AsMemory(used),timeout.Token);if(read==0)break;used+=read;}
                var bodyUntil=ProbeRequestBudget.RetryAt(response,now,Encoding.UTF8.GetString(bytes,0,used));if(bodyUntil>until){until=bodyUntil;ProbeRequestBudget.Block(target.IdnHost,until);}
            }
            catch(Exception ex) when(!cancellation.IsCancellationRequested&&ex is IOException or HttpRequestException or OperationCanceledException){}
            throw new ProbeRateLimitException(until);
        }
        if((int)response.StatusCode!=expectedStatus)throw new InvalidDataException("HTTP "+(int)response.StatusCode);
        await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);using var body=new MemoryStream();var buffer=new byte[4096];
        int limit=expectedBody=="@telegram"?262144:16384;
        while(true){var count=await stream.ReadAsync(buffer,timeout.Token);if(count==0)break;if(body.Length+count>limit)throw new InvalidDataException("Ответ больше лимита");body.Write(buffer,0,count);}
        string text=Encoding.UTF8.GetString(body.ToArray());
        if(!ValidBody(text,expectedStatus,expectedBody))throw new InvalidDataException("Неожиданное содержимое");
        return watch.ElapsedMilliseconds;
    }
}
