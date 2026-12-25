namespace Tunnelito;

// Parse only import operations. Never launch a URI handler or follow a redirect here.
internal static class ClientLinks
{
    static readonly string[] paths=["v2raytun://import/","hiddify://import/","happ://add/","streisand://import/"];
    static readonly string[] queries=["clash://install-config?","clash-verge://install-config?","karing://install-config?","hiddify://install-sub?","sing-box://import-remote-profile?"];
    static bool Starts(string value,string prefix)=>value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
    internal static bool Wrapped(string value)=>paths.Any(p=>Starts(value,p))||queries.Any(p=>Starts(value,p));
    internal sealed class Invalid(string message):FormatException(message);
    static Invalid Bad()=>new("Не удалось прочитать ссылку. Скопируй HTTPS-адрес подписки или ссылку на сервер.");

    internal static string Read(string input)
    {
        var value=HappEncryptedLink.Normalize(input);
        bool wrapped=false;
        for(int depth=0;Wrapped(value);depth++)
        {
            if(depth>=4 || value.Length>120000 || value.Any(char.IsControl))throw Bad();
            wrapped=true;
            var path=paths.FirstOrDefault(p=>Starts(value,p));
            if(path!=null)
            {
                value=value[path.Length..];
                if(!value.Contains("://",StringComparison.Ordinal))
                    value=Uri.UnescapeDataString(value.Split('#',2)[0]);
            }
            else
            {
                var args=value[(value.IndexOf('?')+1)..].Split('#',2)[0].Split('&');
                var urls=args.Where(a=>Starts(a,"url=")).ToArray();
                if(urls.Length!=1 || args.Any(a=>!Starts(a,"url=")&&!Starts(a,"name=")))throw Bad();
                value=Uri.UnescapeDataString(urls[0][4..]);
            }
            if(value.Length==0 || value.Any(char.IsControl))throw Bad();
        }
        if(Starts(value,"happ://crypt")&&!HappEncryptedLink.IsEncrypted(value))
            throw new Invalid("Эта защищённая ссылка Happ не поддерживается. Запроси у провайдера HTTPS-ссылку для другого клиента.");
        if(!wrapped)return value;
        if(Starts(value,"https://"))
        {
            value=value.Split('#',2)[0];
            if(value.Any(char.IsWhiteSpace)||value.Contains('\\'))throw Bad();
            return value;
        }
        if(new[]{"vless://","vmess://","trojan://","ss://"}.Any(p=>Starts(value,p)))return value;
        throw Bad();
    }
}
