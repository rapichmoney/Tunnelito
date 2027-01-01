using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Tunnelito;

internal sealed record MullvadInterfaces(string Tunnel, string TunnelId, int TunnelIndex, IPAddress TunnelIp,
    string EthernetId, int EthernetIndex, IPAddress EthernetIp,
    IPAddress? TunnelV6, IPAddress? PhysicalV6, string PhysicalName)
{
    internal static IPAddress? SelectV6(IEnumerable<IPAddress> values)
    {
        // Link-local, transition and loopback addresses cannot be bound as a public path.
        return values.Where(address => address.AddressFamily == AddressFamily.InterNetworkV6 &&
            !address.IsIPv6LinkLocal && !address.IsIPv6Multicast && !address.IsIPv6Teredo &&
            !address.IsIPv4MappedToIPv6 && !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.IPv6None))
            .OrderBy(address => address.IsIPv6UniqueLocal)
            .ThenBy(address => address.ToString(), StringComparer.Ordinal).FirstOrDefault();
    }

    static IPAddress[] Addresses(NetworkInterface nic) => nic.GetIPProperties().UnicastAddresses
        .Where(a => a.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred)
        .Select(a => a.Address).Where(a => !IPAddress.IsLoopback(a)).ToArray();

    internal static bool PhysicalHasV6()
    {
        try { return SelectV6(Addresses(DirectNetwork.Interface())) != null; }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // A disconnected or ambiguous upstream must not prevent a normal VPN start.
            // Detect() will retry on a subsequent network notification.
            return false;
        }
    }

    internal static MullvadInterfaces Detect(string? name = null)
    {
        var tun = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
            n.Description.Contains("sing-tun", StringComparison.OrdinalIgnoreCase) &&
            (name == null ? n.Name.StartsWith("Tunnelito-", StringComparison.OrdinalIgnoreCase) : n.Name == name)).ToArray();
        if (tun.Length != 1)
            throw new InvalidOperationException("Нужен работающий TUN от Tunnelito.");
        var a = tun[0];
        var b = DirectNetwork.Interface();
        if (a.Id == b.Id) throw new InvalidOperationException("Нужен отдельный сетевой интерфейс для обхода.");
        var tunnel = Addresses(a);
        var physical = Addresses(b);
        static IPAddress V4(IPAddress[] addresses, string alias)
        {
            var ips = addresses.Where(addr => addr.AddressFamily == AddressFamily.InterNetwork).ToArray();
            if (ips.Length != 1)
                throw new InvalidOperationException("Не удалось однозначно определить IPv4 для " + alias + ".");
            return ips[0];
        }

        var tv6 = SelectV6(tunnel);
        var pv6 = SelectV6(physical);
        if (pv6 != null && tv6 == null)
            throw new InvalidOperationException("В сети есть IPv6. Переподключи TUN для обхода по IPv6.");
        return new(a.Name, a.Id, a.GetIPProperties().GetIPv4Properties().Index, V4(tunnel, a.Name),
            b.Id, b.GetIPProperties().GetIPv4Properties().Index, V4(physical, b.Name), tv6, pv6, b.Name);
    }
}

internal sealed class MullvadRoute : IDisposable
{
    internal static readonly string Riot = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!,
        "Riot Games", "Riot Client", "RiotClientServices.exe");
    readonly MullvadDriverLease service = new();
    readonly MullvadLayers layers = new();
    readonly Action<string> log;
    readonly string[] images;
    internal MullvadInterfaces Network { get; }
    MullvadSplitDevice? device;
    bool closed;

    MullvadRoute(MullvadInterfaces network, IEnumerable<string> applications, Action<string> log)
    {
        Network = network;
        this.log = log;
        images = applications.Select(MullvadProcessTable.Image).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (images.Length == 0) throw new InvalidOperationException("Добавь EXE для обхода TUN.");
    }

    internal static MullvadRoute Open(MullvadInterfaces network, IEnumerable<string> applications, Action<string> log)
    {
        var route = new MullvadRoute(network, applications, log);
        try
        {
            route.service.Start();
            log("Mullvad 1.3.1.0 · драйвер загружен");
            route.layers.Open();
            route.device = new MullvadSplitDevice();
            route.device.Initialize(route.layers.Baseline, route.layers.Dns);
            route.device.SetImages(route.images);
            route.device.Bind(network.TunnelIp, network.EthernetIp, network.TunnelV6, network.PhysicalV6);
            log($"ST_DRIVER_STATE_ENGAGED · {network.Tunnel} ({network.TunnelIp}) / {network.PhysicalName} ({network.EthernetIp})");
            route.VerifyImage(Environment.ProcessId, Environment.ProcessPath!, false);
            if (network != MullvadInterfaces.Detect(network.Tunnel)) throw new InvalidOperationException("Интерфейс сменился во время запуска.");
            return route;
        }
        catch (Exception startup)
        {
            try { route.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(startup, cleanup); }
            throw;
        }
    }

    internal void VerifyImage(int pid, string path, bool split)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        var actual = device!.Query(pid);
        if (!string.Equals(actual.Image, MullvadProcessTable.Image(path), StringComparison.OrdinalIgnoreCase) ||
            actual.Split != split)
            throw new InvalidOperationException($"Драйвер не подтвердил правило для {Path.GetFileName(path)} (PID {pid}, Split={actual.Split}).");
        log($"{Path.GetFileName(path)} · PID {pid} · Split={actual.Split}");
    }

    internal void CheckDevice()
    {
        ObjectDisposedException.ThrowIf(closed, this);
        device!.Expect(4);
    }

    internal void Check()
    {
        CheckDevice();
        if (Network != MullvadInterfaces.Detect(Network.Tunnel))
            throw new InvalidOperationException("Изменился адрес TUN или Ethernet.");
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        var errors = new List<Exception>();
        void Cleanup(Action action) { try { action(); } catch (Exception ex) { errors.Add(ex); } }
        if (device != null)
        {
            Cleanup(device.Reset);
            Cleanup(device.Dispose);
        }
        Cleanup(service.Dispose);
        Cleanup(layers.Dispose);
        if (errors.Count != 0) throw new AggregateException("Не удалось снять обход TUN.", errors);
        log("Mullvad · служба и подуровни WFP удалены");
    }
}
