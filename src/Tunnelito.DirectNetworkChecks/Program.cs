using Tunnelito;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
Check(DirectNetwork.SelectInterface([42, 43], [(145, 0), (42, 25), (43, 40)]) == 42, "VPN route cannot beat physical default routes");
Check(DirectNetwork.SelectInterface([42, 43], [(42, 80), (43, 30)]) == 43, "Combined route/interface metric selects the preferred uplink");
Check(DirectNetwork.SelectInterface([43, 42], [(43, 25), (42, 25)]) == 42, "Equal metrics have stable selection");
Check(DirectNetwork.SelectInterface([42, 43], [(43, 70), (43, 20), (42, 30)]) == 43, "Multiple gateways on an interface use its best metric");
Check(DirectNetwork.SelectInterface([42], [(145, 0)]) == -1, "No physical default fails closed instead of probing through VPN");
Check(DirectNetwork.SelectInterface([], [(145, 0)]) == -1, "No eligible interface fails closed");
if (args.Contains("--live"))
{
    var network = DirectNetwork.Interface();
    using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
    DirectNetwork.Bind(socket, network);
    Check(socket.LocalEndPoint != null, "Live socket binds to selected physical interface: " + network.Name);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    await socket.ConnectAsync(new System.Net.IPEndPoint(System.Net.IPAddress.Parse("1.1.1.1"), 443), timeout.Token);
    Check(socket.Connected, "Direct TCP connects while current VPN remains running");
}
