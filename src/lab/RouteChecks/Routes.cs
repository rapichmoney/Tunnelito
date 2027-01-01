using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Tunnelito;

internal static partial class Program
{
    static async Task<Flow> TcpProbe(string target, MullvadInterfaces? ethernet = null, bool tls = false)
    {
        using var c = new TcpClient(AddressFamily.InterNetwork);
        if (ethernet != null) BindEthernet(c.Client, ethernet);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await c.ConnectAsync(IPAddress.Parse(target), 443, timeout.Token);
        var ep = (IPEndPoint)c.Client.LocalEndPoint!;
        var flow = new Flow(ep.Address.ToString(), ep.Port, target, 443);
        Require(Connections(Environment.ProcessId).Any(row => row.Key == flow && row.State == 5),
            "Нет подтверждения PID контрольного TCP-сокета.");
        Log($"Контроль PID {Environment.ProcessId} · {flow} · Established");
        if (tls)
        {
            using var ssl = new System.Net.Security.SslStream(c.GetStream());
            await ssl.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions { TargetHost = "one.one.one.one" }, timeout.Token);
            Log("TLS · " + ssl.SslProtocol + " · сертификат проверен");
        }
        await Task.Delay(250);
        return flow;
    }

    static void CheckFlows(List<Packet> packets, IEnumerable<Flow> flows, int expected, int other, string label, string dir)
    {
        var set = flows.ToHashSet();
        var tx = packets.Where(p => p.Direction == "Tx" && p.Flags != "UDP" && set.Contains(p.Key)).ToList();
        var rx = packets.Where(p => p.Direction == "Rx" && p.Flags != "UDP" && set.Contains(p.Key.Reverse())).ToList();
        var syns = tx.Where(p => p.Component == expected && p.Flags == "S").ToList();
        var verified = syns.Where(s => rx.Any(r => r.Component == expected && r.Key == s.Key.Reverse() && r.Flags == "S."))
            .Select(s => s.Key).Distinct().ToList();
        var unexpected = tx.Count(p => p.Component == other);
        Log($"{label} · TCP с SYN + SYN/ACK {verified.Count} · Tx ID {expected}: {tx.Count(p=>p.Component==expected)} · Tx ID {other}: {unexpected}");
        foreach (var f in verified) Log(label + " · " + f);
        File.WriteAllText(Path.Combine(folder, dir, label + ".json"), JsonSerializer.Serialize(new { expected, other, verified, tx, rx }, new JsonSerializerOptions{WriteIndented=true}));
        Require(verified.Count > 0 && unexpected == 0, "Маршрут не подтверждён для " + label);
    }

    static string? ownerIdentity;
    static void CheckOwner()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", integrated ? "Checks" : "App"));
        string app = integrated ? "Tunnelito.MullvadWindowChecks" : "Tunnelito";
        using var service = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\mullvad-split-tunnel");
        var image = service?.GetValue("ImagePath")?.ToString();
        Require(string.Equals(image?.Replace(@"\??\", ""), Path.Combine(root, "mullvad", "mullvad-split-tunnel.sys"), StringComparison.OrdinalIgnoreCase),
            "Нет службы из тестовой сборки.");
        var owners = new List<int>();
        foreach (var p in Process.GetProcessesByName(app))
        {
            using (p)
                if (string.Equals(p.MainModule?.FileName, Path.Combine(root, app + ".exe"), StringComparison.OrdinalIgnoreCase))
                    owners.Add(p.Id);
        }
        Require(owners.Count == 2, "Нет активной пары окно/контроллер Tunnelito.");
        using var drv = File.OpenRead(Path.Combine(root, "mullvad", "mullvad-split-tunnel.sys"));
        Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(drv)) == MullvadDriverLease.Hash, "Не совпал SHA-256 драйвера.");
        string Digest(string f) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)));
        var dll = Digest(Path.Combine(root, "Tunnelito.dll"));
        if (integrated)
            Require(dll == Digest(Path.Combine(root, "..", "Package", "App", "Tunnelito.dll")),
                "Модуль проверки не совпадает с файлом в архиве.");
        var firewall = Digest(Path.Combine(root, "TunnelitoFirewall.dll"));
        Require(firewall == Digest(Path.Combine(AppContext.BaseDirectory, "TunnelitoFirewall.dll")), "Другая сборка фильтров WFP.");
        string value = string.Join(",", owners.Order()) + "/" + dll + "/" + firewall;
        ownerIdentity ??= value;
        Require(value == ownerIdentity, "Экземпляр сборки изменился.");
        Log($"Подключена лабораторная сборка · PID {string.Join(", ", owners)} · подписанный драйвер {Path.GetFileName(image)}");
        Log("Tunnelito.dll SHA256 " + dll);
        Log("TunnelitoFirewall.dll SHA256 " + firewall);
    }

    static async Task Routes(MullvadInterfaces n, int pid, MullvadRoute? route = null)
    {
        using var riot = Process.GetProcessById(pid);
        void CheckRiot()
        {
            Require(!riot.HasExited && string.Equals(riot.MainModule?.FileName, MullvadRoute.Riot,
                StringComparison.OrdinalIgnoreCase), "Процесс Riot сменился");
        }
        CheckRiot();
        if (route == null) CheckOwner();
        var tun = Capture.Component(n.TunnelIndex);
        var ethernet = Capture.Component(n.EthernetIndex);
        using var capture = new Capture("active", tun, ethernet);
        var existing = Connections(pid).Select(r => r.Key).ToHashSet();
        var seen = new Dictionary<Flow, int>();
        var timer = Stopwatch.StartNew();
        await Task.Delay(500);
        var control = TcpProbe("1.1.1.1");
        long nextCheck = 2000;
        double? first = null;
        while (timer.Elapsed.TotalSeconds < (integrated ? 750 : 340))
        {
            foreach (var row in Connections(pid))
            {
                if (existing.Contains(row.Key) || row.Key.Target == 0) continue;
                if (!seen.TryGetValue(row.Key, out int state) || state != row.State)
                {
                    Log($"Riot PID {pid} · {row.Key} · TCP {row.State}");
                    seen[row.Key] = row.State;
                }
                if (row.State == 5) first ??= timer.Elapsed.TotalSeconds;
            }
            if (timer.ElapsedMilliseconds >= nextCheck)
            {
                if (route != null) route.Check();
                else Require(n == MullvadInterfaces.Detect(n.Tunnel), "Сменился TUN во время измерения.");
                CheckRiot();
                nextCheck += 2000;
            }
            if (first.HasValue && timer.Elapsed.TotalSeconds - first.Value > 5 && control.IsCompleted) break;
            if (control.IsFaulted) await control;
            await Task.Delay(90);
        }
        var c = await control;
        CheckRiot();
        if (route == null) CheckOwner();
        else
        {
            route.VerifyImage(pid, MullvadRoute.Riot, true);
            route.VerifyImage(Environment.ProcessId, Environment.ProcessPath!, false);
        }
        var observations = seen.Keys.ToList();
        var packets = capture.Finish();
        File.WriteAllText(Path.Combine(folder, "sockets.json"), JsonSerializer.Serialize(new {
            riot = new { pid, exe = MullvadRoute.Riot, flows = observations },
            control = new { pid = Environment.ProcessId, exe = Environment.ProcessPath, flow = c }
        }));
        CheckFlows(packets, [c], tun, ethernet, "control", "active");
        CheckFlows(packets, observations, ethernet, tun, "Riot", "active");
        Require(observations.Count > 0 && observations.All(f => f.From == n.EthernetIp.ToString()), "Есть попытка Riot вне Ethernet.");
        Require(c.From == n.TunnelIp.ToString(), "Контрольное соединение вне TUN.");
    }
}
