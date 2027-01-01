using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Tunnelito;

internal static partial class Program
{
    // Use TunnelitoFirewall's dynamic test session, never the persistent desktop policy.
    [DllImport("TunnelitoFirewall.dll", EntryPoint="TunnelitoKillSwitchArm", CharSet=CharSet.Unicode, CallingConvention=CallingConvention.Cdecl)]
    static extern uint Arm(string core, string tunnel, string application);
    [DllImport("TunnelitoFirewall.dll", EntryPoint="TunnelitoKillSwitchState", CallingConvention=CallingConvention.Cdecl)]
    static extern uint State(out uint count);
    [DllImport("TunnelitoFirewall.dll", EntryPoint="TunnelitoKillSwitchRelease", CallingConvention=CallingConvention.Cdecl)]
    static extern uint Release();

    static void CheckWfp(uint expected)
    {
        uint result = State(out var count);
        Require(result == 0 && count == expected, $"WFP 0x{result:X8} · фильтров {count}, ожидалось {expected}");
        Log($"Фильтры Tunnelito для {Path.GetFileName(Environment.ProcessPath)} · {count}");
    }

    static void BindEthernet(Socket s, MullvadInterfaces ethernet)
    {
        s.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(ethernet.EthernetIndex));
        s.Bind(new IPEndPoint(ethernet.EthernetIp, 0));
    }

    const string TestAlias = "TL-RouteCheck";
    const string TestIp = "172.30.52.1";
    const string Target = "1.0.0.1";

    static async Task<int> Denied(MullvadInterfaces? ethernet)
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        if (ethernet != null) BindEthernet(s, ethernet);
        else s.Bind(new IPEndPoint(IPAddress.Any, 0));
        int port = ((IPEndPoint)s.LocalEndPoint!).Port;
        var kind = ethernet == null ? "Обычное соединение" : "С привязкой к Ethernet";
        Log($"{kind} · PID {Environment.ProcessId}, порт {port} > {Target}:443 · попытка");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try { await s.ConnectAsync(IPAddress.Parse(Target), 443, timeout.Token); }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AccessDenied)
        {
            Log($"{kind} · WSAEACCES {e.NativeErrorCode}");
            return port;
        }
        throw new InvalidOperationException("После обрыва удалось открыть соединение " + kind);
    }

    static NetworkInterface? LabAdapter() => NetworkInterface.GetAllNetworkInterfaces().SingleOrDefault(
        n => n.OperationalStatus == OperationalStatus.Up && n.Name == TestAlias);

    [DllImport("TunnelitoFirewall.dll", EntryPoint="TunnelitoKillSwitchTestUdpDrops", CallingConvention=CallingConvention.Cdecl)]
    static extern uint UdpDrops(out uint drops);
    const string UdpTarget = "192.0.2.1";

    static async Task<int> DeniedUdp(MullvadInterfaces network)
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        BindEthernet(s, network);
        int port = ((IPEndPoint)s.LocalEndPoint!).Port;
        var ep = new IPEndPoint(IPAddress.Parse(UdpTarget), 9);
        bool read = UdpDrops(out var before) == 0;
        bool denied = false;
        Log($"UDP через Ethernet · PID {Environment.ProcessId}, порт {port} > {ep}");
        try { await s.SendToAsync(new byte[]{0}, ep); }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AccessDenied) { denied = true; }
        await Task.Delay(750);
        var code = UdpDrops(out var after);
        bool counted = read && code == 0 && after > before;
        Log($"UDP · WSAEACCES={denied}, новые блокировки WFP={counted}");
        Require(denied || counted, "Нет подтверждения блокировки UDP.");
        return port;
    }

    static async Task Failure(MullvadInterfaces original, MullvadRoute? route = null, bool attachToTestAdapter = false)
    {
        var ethernet = Capture.Component(original.EthernetIndex);
        var tun = Capture.Component(original.TunnelIndex);
        string core = Path.Combine(AppContext.BaseDirectory, "sing-box.exe");
        using var binary = File.OpenRead(core);
        Require(Convert.ToHexString(SHA256.HashData(binary)) == "5C19BB3F8C12D4E85B3D47FE63123A7624B314B58DD7A8E32F51004F1C4D2FAF",
            "Нет проверенного тестового sing-box.");
        Require(LabAdapter() == null && !NetworkInterface.GetAllNetworkInterfaces().Any(n =>
            n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == TestIp)),
            "Тестовый адаптер или его адрес занят.");
        var main = Process.GetProcessesByName("sing-box").Single();
        using var mainProcess = main;
        Require(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e =>
            e.Address.Equals(IPAddress.Loopback) && e.Port == 37418), "Нет локального входа Tunnelito.");
        Log($"Основное ядро {main.Id}. Тестовый маршрут {Target}/32, DNS выключен.");
        File.WriteAllText(Path.Combine(folder, "lab.json"), JsonSerializer.Serialize(new
        {
            log = new { level = "error" },
            inbounds = new[] { new { type = "tun", interface_name = TestAlias, address = new[]{TestIp + "/30"},
                dns_mode = "disabled", auto_route = true, strict_route = false, route_address = new[]{Target + "/32"}, stack = "system" } },
            outbounds = new[] { new { type = "socks", version = "5", server = "127.0.0.1", server_port = 37418 } }
        }));
        // Prove the physical path works before applying the scoped protection.
        var direct = await TcpProbe(Target, original);
        Require(direct.From == original.EthernetIp.ToString(), "Не подтверждён исходный выход через Ethernet.");
        using var child = Process.Start(new ProcessStartInfo(core, "run -c lab.json")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        }) ?? throw new Exception("Не удалось запустить тестовый sing-box.");
        CoreLifetime.Attach(child);
        var errors = child.StandardError.ReadToEndAsync();
        var output = child.StandardOutput.ReadToEndAsync();
        bool armed = false;
        try
        {
            for (var i = 0; i < 80; i++)
            {
                if (child.HasExited) throw new InvalidOperationException($"sing-box вышел. {await errors} {await output}");
                if (LabAdapter()?.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == TestIp &&
                    a.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred) == true) break;
                await Task.Delay(150);
            }
            var lab = MullvadInterfaces.Detect(TestAlias);
            Require(lab.TunnelIp.ToString() == TestIp, "Адрес тестового TUN не совпал.");
            int test = Capture.Component(lab.TunnelIndex);
            Require(test != tun && test != ethernet, "Нет отдельного идентификатора адаптера.");
            Log($"Запущено тестовое ядро PID {child.Id}");
            using var attached = attachToTestAdapter ? MullvadRoute.Open(lab, [MullvadRoute.Riot], Log) : null;
            attached?.VerifyImage(RiotPid(), MullvadRoute.Riot, true);
            uint result = Arm(core, TestAlias, Environment.ProcessPath!);
            Require(result == 0, $"WFP · код 0x{result:X8}");
            armed = true;
            CheckWfp(2);
            using (var before = new Capture("before", test, ethernet, tun))
            {
                await Task.Delay(350);
                var connected = await TcpProbe(Target, tls: true);
                Require(connected.From == TestIp, "До обрыва контроль не прошёл через тестовый TUN.");
                var packets = before.Finish();
                CheckFlows(packets, [connected], test, ethernet, "protected", "before");
            }
            using var after = new Capture("failure", ethernet, tun);
            await Task.Delay(350);
            child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
            for (var i = 0; i < 50 && LabAdapter() != null; ++i) await Task.Delay(100);
            Require(LabAdapter() == null && child.HasExited, "Тестовый TUN остался в сети.");
            Log($"Подтверждён обрыв · PID {child.Id} завершён, {TestAlias} отключён");
            CheckWfp(2);
            if (attached != null)
            {
                Log("Исчез именно тот TUN, к которому был привязан Mullvad.");
                attached.Dispose();
                CheckWfp(2);
            }
            else if (route != null) route.Check();
            else
            {
                CheckOwner();
                Require(original == MullvadInterfaces.Detect(original.Tunnel), "Сменился основной TUN.");
            }
            int fallbackPort = await Denied(null);
            int directPort = await Denied(original);
            int udpPort = await DeniedUdp(original);
            await Task.Delay(1000);
            CheckWfp(2);
            var traced = after.Finish();
            var leaked = traced.Where(p => p.Direction == "Tx" &&
                ((p.Key.To == Target && p.Key.Target == 443) || (p.Key.To == UdpTarget && p.Key.Target == 9))).ToArray();
            Log($"После обрыва · выход UDP к {UdpTarget}:9 на обоих адаптерах {leaked.Count(p => p.Key.To == UdpTarget)}");
            Log($"После обрыва · выход к {Target}:443 на Ethernet {leaked.Count(p => p.Component == ethernet)}, на основном TUN {leaked.Count(p => p.Component == tun)}");
            File.WriteAllText(Path.Combine(folder, "failure.json"), JsonSerializer.Serialize(new {
                originalPid = main.Id, stoppedPid = child.Id, test, ethernet, tun, fallbackPort, directPort, udpPort, udpTarget = UdpTarget,
                controlPid = Environment.ProcessId, target = Target, port = 443, leaked
            }));
            Require(leaked.Length == 0, "После обрыва обнаружены пакеты к проверяемому адресу.");
            Require(!main.HasExited, "Основное ядро завершилось.");
        }
        finally
        {
            if (!child.HasExited) { child.Kill(); child.WaitForExit(5000); }
            if (armed)
            {
                Require(Release() == 0, "Не удалось снять тестовые фильтры.");
                CheckWfp(0);
            }
        }
        var restored = await TcpProbe(Target, original);
        var ordinary = await TcpProbe(Target);
        Require(restored.From == original.EthernetIp.ToString() && ordinary.From == original.TunnelIp.ToString(),
            "Исходное подключение не восстановилось.");
        Log("После снятия фильтров обе проверки прошли. Основной TUN работает.");
    }
}
