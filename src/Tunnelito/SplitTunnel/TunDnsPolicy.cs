using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Tunnelito;

// Windows Dnscache is shared. Never split svchost or change the physical adapter's DNS.
// Only Tunnelito-generated profiles are rewritten. The saved subscription stays untouched.
internal static class TunDnsPolicy
{
    internal static IPAddress? SystemServer()
    {
        try { return SelectServer(DirectNetwork.Interface().GetIPProperties().DnsAddresses); }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    // A LAN resolver such as 192.168.1.1 would point into the VPN operator's network.
    // Use the same HTTPS resolver as the full VPN preset if Windows only has a LAN DNS.
    internal static IPAddress? SelectServer(IEnumerable<IPAddress> values)
    {
        static bool Usable(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip)) return false;
            var bytes = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return MullvadInterfaces.SelectV6([ip]) != null && !ip.IsIPv6UniqueLocal &&
                    (bytes[0] & 0xe0) == 0x20 && !(bytes[0] == 0x20 && bytes[1] == 0x02);
            return bytes.Length == 4 && bytes[0] is > 0 and < 224 and not 10 and not 127 &&
                !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) && !(bytes[0] == 192 && bytes[1] == 168) &&
                !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127) && !(bytes[0] == 169 && bytes[1] == 254) &&
                !(bytes[0] == 198 && bytes[1] is 18 or 19);
        }
        return values.Where(Usable).OrderBy(ip => ip.AddressFamily != AddressFamily.InterNetwork).FirstOrDefault();
    }

    internal static string Protect(string config, Func<IPAddress?> systemServer)
    {
        var root = JsonTools.Object(config);
        if (!(root["inbounds"] as JsonArray ?? []).Any(i => JsonTools.Text(i?["type"]) == "tun" &&
            JsonTools.Text(i?["auto_route"]) == "true") || root["dns"]?["servers"] is not JsonArray servers ||
            root["route"] is not JsonObject route || root["outbounds"] is not JsonArray outbounds) return config;
        var resolver = servers.OfType<JsonObject>().FirstOrDefault(o => JsonTools.Text(o["tag"]) == "resolver");
        if (resolver == null || !outbounds.OfType<JsonObject>().Any(o => JsonTools.Text(o["tag"]) == "proxy" &&
            JsonTools.Text(o["type"]) is not ("" or "direct" or "block" or "dns"))) return config;
        if (JsonTools.Text(resolver["type"]) == "local")
        {
            var server = systemServer();
            resolver["type"] = server == null ? "https" : "tcp";
            resolver["server"] = server?.ToString() ?? "1.1.1.1";
            if (server == null) resolver["path"] = "/dns-query";
        }
        resolver["detour"] = "proxy";
        // Application DNS and on-demand domain lookups must go through the tunnel.
        // Only the VPN endpoint itself may need a resolver before the tunnel exists.
        route["default_domain_resolver"] = "resolver";
        foreach (var outbound in outbounds.OfType<JsonObject>().Where(o => o["server"] != null &&
            !IPAddress.TryParse(JsonTools.Text(o["server"]), out _) && o["domain_resolver"] == null))
        {
            const string tag = "tunnelito-endpoint-dns";
            if (!servers.Any(s => JsonTools.Text(s?["tag"]) == tag))
                servers.Add(new JsonObject { ["type"] = "local", ["tag"] = tag });
            outbound["domain_resolver"] = tag;
        }
        return root.ToJsonString(JsonTools.Options);
    }

    internal static bool Protected(string config)
    {
        var root = JsonTools.Object(config);
        var tun = (root["inbounds"] as JsonArray ?? []).FirstOrDefault(t => JsonTools.Text(t?["type"]) == "tun");
        if (JsonTools.Text(tun?["strict_route"]) != "true" || JsonTools.Text(tun?["dns_mode"]) is "disabled" or "native" ||
            root["dns"] is not JsonObject dns || dns["servers"] is not JsonArray servers) return false;
        string final = JsonTools.Text(dns["final"]);
        var resolver = servers.FirstOrDefault(r => JsonTools.Text(r?["tag"]) == final);
        var detour = JsonTools.Text(resolver?["detour"]);
        return detour.Length > 0 && (root["outbounds"] as JsonArray ?? []).Any(o =>
            JsonTools.Text(o?["tag"]) == detour && JsonTools.Text(o?["type"]) is not ("" or "direct" or "block" or "dns"));
    }
}
