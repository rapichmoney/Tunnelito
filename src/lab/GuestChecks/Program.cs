using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Tunnelito;

internal static class Program
{
    static readonly object gate = new();
    static readonly string run = Guid.NewGuid().ToString("N")[..10];
    static readonly string folder = Path.Combine(@"C:\QA\evidence", run);
    static string AppFile(string file) => Path.Combine(AppContext.BaseDirectory, file);
    static void Write(string message)
    {
        lock (gate) File.AppendAllText(Path.Combine(folder, "run.log"), $"{DateTime.UtcNow:O} {message}\r\n");
    }
    static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Write("PASS " + message);
    }
    static bool ServiceExists()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\mullvad-split-tunnel");
        return key != null;
    }
    [DllImport("TunnelitoFirewall.dll", EntryPoint="TunnelitoKillSwitchState", CallingConvention=CallingConvention.Cdecl)]
    static extern uint State(out uint count);
    static uint Filters()
    {
        uint result = State(out uint count);
        if (result != 0) throw new InvalidOperationException($"WFP state failed: {result}");
        return count;
    }

    static bool Lab()
    {
        if (!OperatingSystem.IsWindows() || !Environment.MachineName.Equals("TL-QA-1231", StringComparison.OrdinalIgnoreCase)
            || Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR") != null || !EngineSession.IsAdmin()) return false;
        var active = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
            n.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToArray();
        foreach (var n in active) Console.WriteLine(n.Name + " " + n.Description + " addresses=" + n.GetIPProperties().UnicastAddresses.Count + " gateways=" + n.GetIPProperties().GatewayAddresses.Count);
        active = active.Where(n => n.GetIPProperties().UnicastAddresses.Count != 0 || n.GetIPProperties().GatewayAddresses.Count != 0).ToArray();
        if (active.Length != 1 || active[0].GetPhysicalAddress().ToString() != "0800273112B2") return false;
        var props = active[0].GetIPProperties();
        var addresses = props.UnicastAddresses.Select(a => a.Address).ToArray();
        Console.WriteLine("lab v4=" + addresses.Contains(Probe.V4) + " v6=" + addresses.Contains(Probe.V6) +
            " gateways=" + string.Join(",", props.GatewayAddresses.Select(g => g.Address)) +
            " services=" + ServiceExists() + " filters=" + Filters());
        return addresses.Contains(Probe.V4) && addresses.Contains(Probe.V6) &&
            props.GatewayAddresses.All(g => g.Address.ToString() is "192.0.2.1" or "2001:db8:30::1") &&
            props.GatewayAddresses.Count == 2 && !ServiceExists() && Filters() == 0;
    }

    sealed class Client(string role) : IAsyncDisposable
    {
        public readonly string FileName = AppFile(role + "Probe.exe");
        public int Id => process.Id;
        Process process = null!;
        public async Task Start()
        {
            File.Copy(Environment.ProcessPath!, FileName, true);
            process = Process.Start(new ProcessStartInfo(FileName, "probe")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            })!;
            var ready = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Need(ready == Id.ToString(), $"{role} pid={Id} path={FileName}");
        }
        public async Task<int> Measure(string phase, bool bind, bool expected)
        {
            string tag = $"tl-{run}-{phase}-{role}".ToLowerInvariant();
            await process.StandardInput.WriteLineAsync(tag + (bind ? " bind" : " normal"));
            var data = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(19));
            if (data == null) throw new Exception(await process.StandardError.ReadToEndAsync());
            var items = JsonSerializer.Deserialize<Probe.Sample[]>(data)!;
            int failures = items.Count(sample => sample.Success != expected);
            var result = new { run, phase, role, pid = Id, bind, expected, items, failures };
            File.AppendAllText(Path.Combine(folder, "samples.jsonl"), JsonSerializer.Serialize(result) + "\r\n");
            Write($"{phase} {role} {items.Length - failures}/{items.Length} expected={expected}" +
                string.Concat(items.Where(i => i.Success != expected).Select(i => $" {i.Kind}{i.Family}={i.Error}")));
            return failures;
        }
        public async ValueTask DisposeAsync()
        {
            if (process == null) return;
            process.StandardInput.Close();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { if (!process.HasExited) process.Kill(); }
            process.Dispose();
        }
    }

    static async Task Until(Func<bool> done, string description, TunBypass bypass)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > 25 || bypass.State.State == "error")
                throw new TimeoutException(description + " / " + bypass.State);
            await Task.Delay(100);
        }
        Write("PASS " + description);
    }

    static async Task Pkt(string action, string file, params string[] arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pktmon.exe"))
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add(action);
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
        File.WriteAllText(Path.Combine(folder, file), await stdout + await stderr);
        Need(process.ExitCode == 0, "pktmon " + action + " " + file);
    }
    static void RecordNetwork(string phase)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.OperationalStatus == OperationalStatus.Up))
        {
            var props = nic.GetIPProperties();
            if (props.UnicastAddresses.Count == 0) continue;
            Write($"{phase} {nic.Name} {nic.Description} {nic.Id} addr={string.Join(",", props.UnicastAddresses.Select(a => a.Address))} dns={string.Join(",", props.DnsAddresses)}");
        }
        Write($"{phase} filters={Filters()} service={ServiceExists()}");
    }

    static async Task Test(string mode)
    {
        Write($"RUN {run} mode={mode} machine={Environment.MachineName} os={Environment.OSVersion.Version}");
        foreach (var file in new[] { "Tunnelito.dll", "sing-box.exe", @"mullvad\mullvad-split-tunnel.sys", "TunnelitoFirewall.dll" })
        {
            using var stream = File.OpenRead(AppFile(file));
            Write(file + " sha256=" + Convert.ToHexString(SHA256.HashData(stream)));
        }
        var store = new Store(Path.Combine(@"C:\QA\runtime", run));
        var profile = new Profile
        {
            Name = "Private dual stack", Managed = true, SystemProxy = false, Tun = true, Dns = mode == "explicit" ? "198.51.100.42" : "system",
            Executable = AppFile("sing-box.exe"), Host = "192.0.2.1", Port = 18388,
            Config = JsonSerializer.Serialize(new
            {
                log = new { level = "warn" },
                outbounds = new[] { new { type = "shadowsocks", tag = "proxy", server = "192.0.2.1", server_port = 18388,
                    method = "chacha20-ietf-poly1305", password = File.ReadAllText(@"C:\QA\peer-code.txt").Trim() } }
            })
        };
        store.Settings.Connection = null;
        store.Settings.KillSwitchEnabled = store.Settings.DiscordSplit = false;
        store.Settings.SharedQuickRoutes = [];
        store.Settings.Engines["sing-box"] = profile.Executable;
        store.Profiles.Add(profile);
        var session = new EngineSession(store, Write);
        var bypass = session.Bypass;
        string? status = null;
        bypass.Changed += () =>
        {
            if (status != bypass.State.State) Write("bypass " + bypass.State);
            status = bypass.State.State;
        };
        await using var split = new Client("Split");
        await using var normal = new Client("Control");
        await split.Start();
        await normal.Start();
        int failures = 0;
        async Task Pair(string phase, bool expected = true, bool bind = false)
        {
            RecordNetwork(phase);
            int[] checks = await Task.WhenAll(split.Measure(phase, bind, expected), normal.Measure(phase, bind, expected));
            failures += checks.Sum();
        }
        bool tracing = false;
        await Pair("base");
        await Pair("forcedbase", true, true);
        Need(failures == 0, "functional dual-stack baseline before any WFP changes");
        await bypass.Save(true, [split.FileName]);
        Need(bypass.State.State == "waiting", "no external interface before TUN");
        try
        {
            await session.Connect(profile, false);
            var active = KillSwitch.Tunnel(session.ActiveRuntimeConfig);
            Write($"core={session.Proxy?.Id} alias={active} dns=" + JsonTools.Object(session.ActiveRuntimeConfig)["dns"]?.ToJsonString());
            await Until(() => bypass.State.State == "active" && bypass.State.Processes?.GetValueOrDefault(split.FileName) == split.Id &&
                ServiceExists(), "driver verified exact path and split pid", bypass);
            var adapters = MullvadInterfaces.Detect(active);
            Need(adapters.PhysicalV6 != null && adapters.TunnelV6 != null && adapters.EthernetIp.Equals(Probe.V4), "two address families registered");
            await Pkt("list", "adapters.json", "--json");
            await Pkt("start", "start.log", "--capture", "--comp", "nics", "--pkt-size", "0", "--file-name", "traffic.etl", "--file-size", "128");
            tracing = true;
            await Pair("split");
            await bypass.Save(false, [split.FileName]);
            Need(!ServiceExists() && !KillSwitch.Armed, "no service after disabling bypass");
            await Pair("normal");
            await bypass.Save(true, [split.FileName]);
            await Until(() => bypass.State.State == "active" && bypass.State.Processes?.GetValueOrDefault(split.FileName) == split.Id,
                "driver reapplied without restarting core", bypass);
            await Pair("again");

            await KillSwitchBootstrap.Prepare(store.Folder, profile);
            store.Settings.KillSwitchEnabled = true;
            KillSwitch.Arm(session.Executable(profile), active);
            session.SetKillSwitchPreference(true);
            await bypass.GuardChanged(true);
            Need(Filters() == 2 && !ServiceExists() && bypass.State.State == "guard", "production WFP active, no direct exception");
            await Pair("guard");
            await Pair("forcedguard", false, true);
            using var core = Process.GetProcessById(session.Proxy!.Id);
            Need(core.MainModule!.FileName.Equals(profile.Executable, StringComparison.OrdinalIgnoreCase) && core.StartTime >= Process.GetCurrentProcess().StartTime,
                "exclusive guest test core " + core.Id);
            Write("crash " + core.Id);
            core.Kill();
            await core.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            await Until(() => !session.Busy && session.Proxy == null && !ServiceExists() && session.Mode == ConnectionMode.Off &&
                NetworkInterface.GetAllNetworkInterfaces().All(n => n.Name != active || n.OperationalStatus != OperationalStatus.Up),
                "core crash and adapter disappearance", bypass);
            Need(Filters() == 2, "both global filters remain after crash");
            await Pair("lost", false);
            await Pair("forcedlost", false, true);
            Need(Filters() == 2 && !session.ProxyRunning, "no silent release or restart");
            await session.Connect(profile, false);
            string next = KillSwitch.Tunnel(session.ActiveRuntimeConfig);
            await Until(() => NetworkInterface.GetAllNetworkInterfaces().Any(n => n.Name == next && n.GetIPProperties().UnicastAddresses.Any(u =>
                u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !u.Address.IsIPv6LinkLocal &&
                u.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred)), "new TUN IPv6 is ready", bypass);
            Need(next != active && Filters() == 2 && !ServiceExists() && bypass.State.State == "guard", "protected reconnect rebound to a new TUN");
            await Pkt("list", "adapters-next.json", "--json");
            await Pair("reconnected");
            await session.StopAll();
            Need(Filters() == 0 && !ServiceExists(), "explicit stop released the global filters");
            await Task.Delay(750);
            await Pair("restored");
            await Pair("forcedrestored", true, true);
        }
        finally
        {
            try { if (session.ProxyRunning) await session.StopAll(); }
            finally
            {
                if (KillSwitch.Armed) KillSwitch.Release();
                await bypass.Disconnected();
                if (tracing)
                {
                    await Pkt("stop", "stop.log");
                    await Pkt("etl2pcap", "pcap.log", "traffic.etl", "--out", "traffic.pcapng");
                }
            }
        }
        Need(failures == 0, $"probe mismatches={failures}");
        Need(Lab(), "guest returned to baseline");
    }

    [STAThread] static int Main(string[] args)
    {
        if (args is ["--mullvad-worker"]) return MullvadLabSession.Worker().GetAwaiter().GetResult();
        if (args is ["probe"]) return Probe.Run().GetAwaiter().GetResult();
        if (args is not (["system"] or ["explicit"]) || !Lab()) return 2;
        Directory.CreateDirectory(folder);
        Console.WriteLine("run " + run);
        var thread = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(thread));
        int code = 1;
        thread.BeginInvoke(new Action(async () =>
        {
            try { await Test(args[0]); Write("DONE"); code = 0; }
            catch (Exception ex) { Write("FAIL " + ex); }
            finally { thread.BeginInvokeShutdown(DispatcherPriority.Background); }
        }));
        Dispatcher.Run();
        return code;
    }
}
