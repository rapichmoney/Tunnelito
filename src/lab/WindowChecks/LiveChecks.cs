using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Tunnelito;

internal static partial class Program
{
    static string RouteTool(string file) => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "RouteChecks", file));

    static async Task WaitLive(Func<bool> done, string reason, TunBypass bypass)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > 20 || bypass.State.State == "error")
                throw new TimeoutException(reason + " · " + bypass.State.Text + " · " + bypass.State.Detail);
            await Task.Delay(80);
        }
        Write("PASS " + reason);
    }

    static async Task Live(string mode)
    {
        Assert(EngineSession.IsAdmin(), "Права администратора для временного драйвера");
        Assert(!ServiceExists() && !KillSwitch.Armed, "Служба Mullvad свободна, глобальная защита не активна");
        var network = MullvadInterfaces.Detect();
        using var main = Process.GetProcessesByName("sing-box").Single();
        Write("Рабочий TUN " + network.Tunnel + ", исходный PID " + main.Id);
        var data = Path.Combine(folder, "profile");
        Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR", data);
        using var file = File.OpenRead(RouteTool("sing-box.exe"));
        Assert(Convert.ToHexString(SHA256.HashData(file)) == "5C19BB3F8C12D4E85B3D47FE63123A7624B314B58DD7A8E32F51004F1C4D2FAF",
            "Хеш тестового ядра проверен");
        if (mode is "live" or "live-session") await LiveSession(data, main, network);
        if (mode is "live" or "live-capture" or "live-routes") await LiveCapture(data, main, network, mode == "live-routes");
        Assert(!ServiceExists() && !KillSwitch.Armed, "Временная служба удалена, глобальная защита не менялась");
        Assert(!main.HasExited && network == MullvadInterfaces.Detect(), "Сохранились основной TUN, его адрес и исходное ядро");
    }

    // Only the documentation address enters this adapter. No DNS or system proxy changes.
    static async Task LiveSession(string data, Process main, MullvadInterfaces network)
    {
        const string address = "192.0.2.86/32";
        var store = new Store(Path.Combine(data, "session"));
        var profile = new Profile
        {
            Name = "Изолированный маршрут",
            Executable = RouteTool("sing-box.exe"),
            SystemProxy = false, Tun = true,
            Config = JsonSerializer.Serialize(new
            {
                log = new { level = "error" },
                inbounds = new[] { new { type = "tun", tag = "in-test", address = new[]{"172.30.56.1/30"}, dns_mode = "disabled",
                    auto_route = true, strict_route = false, route_address = new[]{address}, stack = "system" } },
                outbounds = new[] { new { type = "direct", tag = "direct" } }
            })
        };
        store.Settings.Connection = null;
        store.Settings.SharedQuickRoutes = [];
        store.Settings.KillSwitchEnabled = store.Settings.DiscordSplit = false;
        store.Profiles.Add(profile);
        var config = JsonTools.Object(RuntimePolicy.Config(profile, store.Settings, ConnectionMode.VpnOnly));
        var input = config["inbounds"]!.AsArray().Single()!;
        Assert(JsonTools.Text(input["type"]) == "tun" && JsonTools.Text(input["dns_mode"]) == "disabled"
            && JsonTools.Text(input["strict_route"]) == "false" && JsonTools.Text(input["route_address"]!.AsArray().Single()) == address
            && !profile.SystemProxy && !store.Settings.KillSwitchEnabled, "Тест ограничен маршрутом 192.0.2.86/32, без DNS и прокси Windows");
        var session = new EngineSession(store, Write);
        var bypass = session.Bypass;
        await bypass.Save(true, [RouteTool("Tunnelito.RouteChecks.exe")]);
        Assert(bypass.State.State == "waiting" && !ServiceExists(), "Чужой TUN не активировал сохранённое правило");
        try
        {
            await session.Connect(profile, false);
            var active = KillSwitch.Tunnel(session.ActiveRuntimeConfig);
            Assert(active != network.Tunnel && session.Proxy!.Id != main.Id, "Запущен отдельный sing-box");
            await WaitLive(() => bypass.State.State == "active" && ServiceExists() && bypass.State.Detail.Contains(active),
                "EngineSession сам запустил обход на новом TUN " + active, bypass);
            await session.StopAll();
            await WaitLive(() => !ServiceExists() && bypass.State.State == "waiting",
                "Штатная остановка удалила службу и сохранила список", bypass);
            await session.Connect(profile, false);
            var next = KillSwitch.Tunnel(session.ActiveRuntimeConfig);
            await WaitLive(() => next != active && bypass.State.State == "active" && ServiceExists() && bypass.State.Detail.Contains(next),
                "Обход вернулся после смены адаптера на " + next, bypass);
            using var test = Process.GetProcessById(session.Proxy!.Id);
            Assert(test.Id != main.Id && string.Equals(test.MainModule!.FileName, RouteTool("sing-box.exe"), StringComparison.OrdinalIgnoreCase),
                "Подтверждён PID тестового процесса " + test.Id + " перед имитацией обрыва");
            test.Kill();
            await test.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
            await WaitLive(() => !ServiceExists() && bypass.State.State == "waiting" && !session.Busy && session.Proxy == null,
                "Аварийный выход тестового ядра снял обход", bypass);
            Assert(!main.HasExited && network == MullvadInterfaces.Detect(), "После обрыва остался только рабочий TUN");
        }
        finally { await session.StopAll(); }
    }

    static async Task LiveCapture(string data, Process main, MullvadInterfaces network, bool routesOnly)
    {
        Assert(network == MullvadInterfaces.Detect() && !main.HasExited && !ServiceExists() && !KillSwitch.Armed,
            "Начало замера на прежнем TUN без замены занятой службы");
        var store = new Store(Path.Combine(data, "capture"));
        var session = new EngineSession(store, Write);
        var bypass = session.Bypass;
        await bypass.Save(true, [MullvadRoute.Riot]);
        try
        {
            // Report the already running user's adapter to the same controller. Do not
            // take ownership of their core, reconfigure it or stop their EngineSession.
            await bypass.Connected("sing-box", Runtime(network.Tunnel), main, false);
            bool Active() => bypass.State.State == "active" && bypass.State.Processes?.GetValueOrDefault(MullvadRoute.Riot) > 0;
            await WaitLive(Active, "Рабочий процесс подтвердил Riot на " + network.Tunnel, bypass);
            var editor = new MullvadLabWindow(bypass) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -3100, Top = -3100,
                ShowActivated = false, ShowInTaskbar = false };
            editor.Show();
            await Task.Delay(360);
            Save(editor, "live-editor");
            editor.Close();
            Assert(Active() && ServiceExists(), "Закрытие редактора сохранило активный обход");
            if (!routesOnly)
            {
                await bypass.GuardChanged(true);
                Assert(!ServiceExists() && bypass.State.State == "guard", "Сигнал контроллеру о защите снял драйвер без изменения WFP глобального kill switch");
                await bypass.GuardChanged(false);
                await WaitLive(Active, "Правила вернулись при снятии сигнала защиты", bypass);
            }
            string[] commands = routesOnly ? ["integrated"] : ["integrated-failure", "integrated"];
            foreach (string command in commands)
            {
                Assert(!main.HasExited && Active(), "Перед " + command + " правило активно, PID " + bypass.State.Processes![MullvadRoute.Riot]);
                using var capture = Process.Start(new ProcessStartInfo(RouteTool("Tunnelito.RouteChecks.exe"), command)
                {
                    WorkingDirectory = Path.GetDirectoryName(RouteTool("Tunnelito.RouteChecks.exe"))!,
                    UseShellExecute = false, CreateNoWindow = true
                })!;
                Write("Запуск " + command + " · PID " + capture.Id);
                await capture.WaitForExitAsync();
                Assert(capture.ExitCode == 0 && !main.HasExited && Active() && network == MullvadInterfaces.Detect(),
                    command + " · захват завершён с кодом " + capture.ExitCode + ", исходный TUN сохранён");
            }
        }
        finally
        {
            await bypass.Disconnected();
            Write("После захвата · служба Mullvad " + (ServiceExists() ? "присутствует" : "снята"));
        }
    }
}
