using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

internal static class Probe
{
    internal record Sample(string Name, string Kind, int Family, bool Bound, string Local, string Remote, bool Success, string Error);
    internal static readonly IPAddress V4 = IPAddress.Parse("192.0.2.2"), V6 = IPAddress.Parse("2001:db8:30::2");
    static IPAddress Destination(bool v6) => IPAddress.Parse(v6 ? "2001:db8:31::42" : "198.51.100.42");

    // Never use the tunnel client's own resolver. Exercise the normal Windows Winsock API.
    static async Task<Sample> Resolve(string name, bool v6)
    {
        name += ".tunnelito.test";
        var target = Destination(v6);
        using var limit = new CancellationTokenSource(6500);
        string error;
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(name, target.AddressFamily, limit.Token);
            if (addresses.Contains(target)) return new(name, "dns", v6 ? 6 : 4, false, "", target.ToString(), true, "");
            error = "Unexpected answer " + string.Join(",", addresses.Select(ip => ip.ToString()));
        }
        catch (SocketException e) { error = e.SocketErrorCode.ToString(); }
        catch (OperationCanceledException) { error = "timeout"; }
        return new(name, "dns", v6 ? 6 : 4, false, "", target.ToString(), false, error);
    }

    static async Task<Sample> Exchange(string name, bool v6, string kind, bool bind)
    {
        var remote = new IPEndPoint(Destination(v6), 18381);
        bool udp = kind != "tcp";
        using var socket = new Socket(remote.AddressFamily, udp ? SocketType.Dgram : SocketType.Stream, udp ? ProtocolType.Udp : ProtocolType.Tcp);
        using var limit = new CancellationTokenSource(3800);
        var token = limit.Token;
        var question = Encoding.ASCII.GetBytes(name + "\n");
        var answer = new byte[256];
        string error = "", local = "";
        try
        {
            if (bind)
            {
                var ip = v6 ? V6 : V4;
                var nic = NetworkInterface.GetAllNetworkInterfaces().Single(n => n.GetPhysicalAddress().ToString() == "0800273112B2" &&
                    n.GetIPProperties().UnicastAddresses.Any(entry => entry.Address.Equals(ip)));
                var props = nic.GetIPProperties();
                if (v6) socket.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)31, props.GetIPv6Properties().Index);
                else socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(props.GetIPv4Properties().Index));
                socket.Bind(new IPEndPoint(ip, 0));
                local = socket.LocalEndPoint!.ToString()!;
            }
            int size;
            if (kind == "sendto")
            {
                await socket.SendToAsync(question, SocketFlags.None, remote, token);
                local = socket.LocalEndPoint?.ToString() ?? "";
                var received = await socket.ReceiveFromAsync(answer, SocketFlags.None, new IPEndPoint(v6 ? IPAddress.IPv6Any : IPAddress.Any, 0), token);
                size = received.ReceivedBytes;
                if (!received.RemoteEndPoint.Equals(remote)) error = "unexpected peer";
            }
            else
            {
                await socket.ConnectAsync(remote, token);
                local = socket.LocalEndPoint!.ToString()!;
                await socket.SendAsync(question, SocketFlags.None, token);
                size = await socket.ReceiveAsync(answer, SocketFlags.None, token);
                if (!udp)
                    while (size > 0 && size < question.Length)
                    {
                        int n = await socket.ReceiveAsync(answer.AsMemory(size), SocketFlags.None, token);
                        if (n == 0) break;
                        size += n;
                    }
            }
            if (!answer.AsSpan(0, size).SequenceEqual(question)) error = "wrong echo";
        }
        catch (SocketException e) { error = e.SocketErrorCode.ToString(); }
        catch (OperationCanceledException) { error = "timeout"; }
        return new(name, kind, v6 ? 6 : 4, bind, local, remote.ToString(), error.Length == 0, error);
    }

    internal static async Task<int> Run()
    {
        Console.WriteLine(Environment.ProcessId);
        while (Console.ReadLine() is { } instruction)
        {
            string[] fields = instruction.Split(' ');
            if (fields.Length != 2 || !fields[0].StartsWith("tl-")) return 1;
            var jobs = new List<Task<Sample>>();
            foreach (bool v6 in new[] { false, true })
            {
                string prefix = fields[0] + (v6 ? "-6-" : "-4-");
                if (fields[1] != "bind") jobs.Add(Resolve(prefix + "dns", v6));
                foreach (string kind in new[] { "tcp", "udp", "sendto" })
                    jobs.Add(Exchange(prefix + kind, v6, kind, fields[1] == "bind"));
            }
            Console.WriteLine(JsonSerializer.Serialize(await Task.WhenAll(jobs)));
        }
        return 0;
    }
}
