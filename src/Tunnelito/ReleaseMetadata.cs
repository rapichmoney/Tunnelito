using System.IO;
using System.Net;
using System.Net.Http;

namespace Tunnelito;

public sealed class ReleaseLimit(DateTimeOffset until) : HttpRequestException("GitHub временно ограничил проверку обновлений.")
{
    public DateTimeOffset Until { get; } = until;
}

public sealed class ReleaseMetadata
{
    internal static readonly ReleaseMetadata Shared = new();
    readonly SemaphoreSlim gate = new(1,1);
    readonly Dictionary<string,(DateTimeOffset Expires,string Body)> cache = new();
    DateTimeOffset retry;

    public async Task<string> Read(HttpClient client,string url,CancellationToken cancel,int maxBytes=8_000_000)
    {
        await gate.WaitAsync(cancel);
        try
        {
            var now=DateTimeOffset.UtcNow;
            if(retry>now)throw new ReleaseLimit(retry);
            if(cache.TryGetValue(url,out var hit) && hit.Expires>now)return hit.Body;
            using var response=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,cancel);
            string? Header(string name)=>response.Headers.TryGetValues(name,out var values)?values.FirstOrDefault():null;
            bool depleted=Header("X-RateLimit-Remaining")=="0";
            if(response.StatusCode==HttpStatusCode.TooManyRequests ||
                response.StatusCode==HttpStatusCode.Forbidden && (depleted || response.Headers.RetryAfter!=null ||
                response.ReasonPhrase?.Contains("rate limit",StringComparison.OrdinalIgnoreCase)==true ||
                (await Body(response,65536,cancel)).Contains("rate limit",StringComparison.OrdinalIgnoreCase)))
            {
                now=DateTimeOffset.UtcNow;
                var after=response.Headers.RetryAfter;
                retry=after?.Date ?? now+(after?.Delta ?? TimeSpan.FromMinutes(2));
                if(depleted && long.TryParse(Header("X-RateLimit-Reset"),out var seconds) && seconds>0 && seconds<253402300799)
                {
                    var reset=DateTimeOffset.FromUnixTimeSeconds(seconds);
                    if(reset>now && (after==null || reset>retry))retry=reset;
                }
                if(retry<now.AddSeconds(15))retry=now.AddSeconds(15);
                retry=retry.AddSeconds(2);
                throw new ReleaseLimit(retry);
            }
            response.EnsureSuccessStatusCode();
            string body=await Body(response,maxBytes,cancel);
            cache[url]=(now.AddMinutes(2),body);
            return body;
        }
        finally {gate.Release();}
    }

    static async Task<string> Body(HttpResponseMessage response,int maxBytes,CancellationToken cancel)
    {
        await using var stream=await response.Content.ReadAsStreamAsync(cancel);
        using var memory=new MemoryStream();
        var buffer=new byte[65536];
        int read;
        while((read=await stream.ReadAsync(buffer,cancel))>0)
        {
            if(memory.Length+read>maxBytes)throw new InvalidDataException("Слишком большой ответ GitHub.");
            memory.Write(buffer,0,read);
        }
        return System.Text.Encoding.UTF8.GetString(memory.ToArray());
    }
}
