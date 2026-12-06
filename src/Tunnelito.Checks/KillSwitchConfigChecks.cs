using System.Text.Json;
using System.Text.Json.Nodes;
using Tunnelito;

static class KillSwitchConfigChecks
{
    public static void Run(Action<bool,string> check)
    {
        check(!new Preferences().KillSwitchEnabled,"Kill switch defaults off for existing installations");
        string folder=Path.Combine(Path.GetTempPath(),"Tunnelito-bootstrap-QA-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string cache=Path.Combine(folder,"kill-switch-bootstrap.json");File.WriteAllText(cache,JsonSerializer.Serialize(new Dictionary<string,string>{{"vpn.example","203.0.113.8"}}));
        string config="""{"inbounds":[{"type":"tun","auto_route":true,"interface_name":"test-tun"}],"outbounds":[{"type":"vless","server":"vpn.example","tls":{"enabled":true},"transport":{"type":"ws"}},{"type":"trojan","server":"vpn.example","tls":{"enabled":true,"server_name":"explicit.example"},"transport":{"type":"ws","headers":{"Host":"host.example"}}}]}""";
        var root=JsonTools.Object(KillSwitchBootstrap.Pin(folder,config));
        check(root["outbounds"]![0]!["server"]!.ToString()=="203.0.113.8"&&root["outbounds"]![0]!["tls"]!["server_name"]!.ToString()=="vpn.example","Bootstrap pins transport address while preserving TLS hostname verification");
        check(root["outbounds"]![0]!["transport"]!["headers"]!["Host"]!.ToString()=="vpn.example","Bootstrap preserves default WebSocket host");
        check(root["outbounds"]![1]!["tls"]!["server_name"]!.ToString()=="explicit.example"&&root["outbounds"]![1]!["transport"]!["headers"]!["Host"]!.ToString()=="host.example","Explicit TLS and WebSocket host settings are retained");
        check(KillSwitch.Tunnel(config)=="test-tun"&&KillSwitch.Tunnel("""{"inbounds":[{"type":"tun","auto_route":false,"interface_name":"partial"}]}""")=="","Kill switch requires a TUN with automatic routes");
        File.Delete(cache);
    }
}
