using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Tunnelito;

public sealed class ProbeRateLimitException(DateTimeOffset until):HttpRequestException("Сервис ограничил запросы. Проверка приостановлена до "+until.ToLocalTime().ToString("HH:mm:ss"))
{
    public DateTimeOffset Until{get;}=until;
}
public static class ProbeRequestBudget
{
    static readonly ConcurrentDictionary<string,SemaphoreSlim> Gates=new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string,DateTimeOffset> Last=new(StringComparer.OrdinalIgnoreCase);
    static readonly object Sync=new();
    static string FileName=>Path.Combine(UserData.Folder,"probe-rate-limits.json");
    static Dictionary<string,DateTimeOffset> Read()
    {
        try{return File.Exists(FileName)?JsonSerializer.Deserialize<Dictionary<string,DateTimeOffset>>(File.ReadAllText(FileName))??[]:[];}
        catch(Exception e) when(e is IOException or JsonException){return [];}
    }
    public static DateTimeOffset RetryAt(HttpResponseMessage response,DateTimeOffset now,string? body=null)
    {
        if(body!=null)
        {
            try{using var json=JsonDocument.Parse(body);if(json.RootElement.ValueKind==JsonValueKind.Object&&json.RootElement.TryGetProperty("retry_after",out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetDouble(out var duration)&&double.IsFinite(duration)&&duration>0&&duration<31536000)return now.AddSeconds(duration);}
            catch(JsonException){}
        }
        var retry=response.Headers.RetryAfter;
        if(retry?.Date is {} date&&date>now)return date;
        if(retry?.Delta is {} delta&&delta>TimeSpan.Zero)return now+delta;
        if(response.Headers.TryGetValues("X-RateLimit-Reset-After",out var values)&&double.TryParse(values.FirstOrDefault(),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var seconds)&&double.IsFinite(seconds)&&seconds>0&&seconds<31536000)return now.AddSeconds(seconds);
        return now.AddMinutes(15);
    }
    public static void Block(string host,DateTimeOffset until)
    {
        lock(Sync)
        {
            var values=Read();if(values.GetValueOrDefault(host)>until)return;values[host]=until;
            Directory.CreateDirectory(UserData.Folder);File.WriteAllText(FileName+".tmp",JsonSerializer.Serialize(values));File.Move(FileName+".tmp",FileName,true);
        }
    }
    public static async Task<IDisposable> Enter(string host,CancellationToken cancellation)
    {
        var gate=Gates.GetOrAdd(host,_=>new(1));await gate.WaitAsync(cancellation);
        try
        {
            DateTimeOffset until,last;
            lock(Sync){until=Read().GetValueOrDefault(host);last=Last.GetValueOrDefault(host);}
            if(until>DateTimeOffset.UtcNow)throw new ProbeRateLimitException(until);
            var delay=last.AddSeconds(1)-DateTimeOffset.UtcNow;if(delay>TimeSpan.Zero)await Task.Delay(delay,cancellation);
            lock(Sync)Last[host]=DateTimeOffset.UtcNow;
            return new Slot(gate);
        }
        catch{gate.Release();throw;}
    }
    sealed class Slot(SemaphoreSlim gate):IDisposable{public void Dispose()=>gate.Release();}
}
