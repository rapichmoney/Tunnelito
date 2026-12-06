using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace Tunnelito;

public static class DirectNetwork
{
    public static NetworkInterface Interface()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 && !n.Description.Contains("virtual", StringComparison.OrdinalIgnoreCase) && !n.Description.Contains("tun", StringComparison.OrdinalIgnoreCase) && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork) && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork)).ToArray();
        var routes = DefaultRoutes();
        int index = SelectInterface(interfaces.Select(n => n.GetIPProperties().GetIPv4Properties().Index), routes);
        return interfaces.FirstOrDefault(n => n.GetIPProperties().GetIPv4Properties().Index == index)
            ?? throw new InvalidOperationException("Не найден обычный IPv4-интерфейс с маршрутом в интернет для прямой проверки.");
    }

    // The legacy IPv4 table reports the combined route and interface metric.
    // Only eligible physical interfaces participate, even when a VPN owns the default route.
    internal static int SelectInterface(IEnumerable<int> candidates, IEnumerable<(int Index, uint Metric)> routes)
    {
        var eligible = candidates.ToHashSet();
        return routes.Where(r => eligible.Contains(r.Index)).OrderBy(r => r.Metric)
            .ThenBy(r => r.Index).Select(r => r.Index).FirstOrDefault(-1);
    }

    private static List<(int Index, uint Metric)> DefaultRoutes()
    {
        uint size = 0;
        uint status = GetIpForwardTable(IntPtr.Zero, ref size, false);
        if (status != 122 && status != 0) throw new Win32Exception((int)status, "Не удалось прочитать маршруты Windows.");
        for (int attempt = 0; attempt < 3; attempt++)
        {
            IntPtr buffer = Marshal.AllocHGlobal(checked((int)size));
            try
            {
                uint allocated = size;
                status = GetIpForwardTable(buffer, ref size, false);
                if (status == 122) continue; // Route table changed between the two calls.
                if (status != 0) throw new Win32Exception((int)status, "Не удалось прочитать маршруты Windows.");
                int count = Marshal.ReadInt32(buffer), rowSize = Marshal.SizeOf<ForwardRow>();
                if (count < 0 || 4L + (long)count * rowSize > allocated) throw new InvalidOperationException("Некорректная таблица маршрутов Windows.");
                var routes = new List<(int, uint)>();
                for (int i = 0; i < count; i++)
                {
                    var row = Marshal.PtrToStructure<ForwardRow>(IntPtr.Add(buffer, 4 + i * rowSize));
                    if (row.Destination == 0 && row.Mask == 0 && row.NextHop != 0 && row.Type == 4 && row.Metric1 != uint.MaxValue)
                        routes.Add((checked((int)row.Index), row.Metric1));
                }
                return routes;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new InvalidOperationException("Маршруты Windows меняются. Повтори проверку через несколько секунд.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ForwardRow
    {
        public uint Destination, Mask, Policy, NextHop, Index, Type, Protocol, Age, NextHopAs;
        public uint Metric1, Metric2, Metric3, Metric4, Metric5;
    }
    [DllImport("iphlpapi.dll")]
    private static extern uint GetIpForwardTable(IntPtr table, ref uint size, [MarshalAs(UnmanagedType.Bool)] bool order);
    public static void Bind(Socket socket, NetworkInterface network)
    {
        var properties = network.GetIPProperties();
        socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(properties.GetIPv4Properties().Index)); // Windows IP_UNICAST_IF
        socket.Bind(new IPEndPoint(properties.UnicastAddresses.First(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Address, 0));
    }
    public static SocketsHttpHandler Handler(NetworkInterface network) => new()
    {
        UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(6),
        ConnectCallback = async (context, cancellation) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, cancellation);
            Exception? last = null;
            foreach (var address in addresses)
            {
                // Do not report a fake-IP path through another VPN as a direct test.
                var bytes = address.GetAddressBytes();
                if (bytes[0] == 198 && bytes[1] is 18 or 19) continue;
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try { Bind(socket, network); await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellation); return new NetworkStream(socket, true); }
                catch (Exception ex) { socket.Dispose(); if (cancellation.IsCancellationRequested) throw; last = ex; }
            }
            throw new HttpRequestException("Прямое подключение через " + network.Name + " не удалось. Проверь DNS и доступность IPv4.", last);
        }
    };
}
