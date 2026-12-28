using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tunnelito;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var folder = Path.Combine(Path.GetTempPath(), "Tunnelito-first-run-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR", folder);
        Environment.SetEnvironmentVariable("TUNNELITO_INLINE_OVERLAY", "1");
        var store = new Store(folder);
        bool configured = args.Contains("--configured");
        if (configured)
        {
            foreach (var name in new[] { "NL Netherlands", "SE Sweden", "FR France", "GB United Kingdom", "US United States" })
                store.Profiles.Add(new Profile { Name = name, SubscriptionGroup = "Демонстрационные серверы", Config = "{}" });
        }
        var settings = store.Settings;
        settings.UiMode = "orbit";
        settings.TrayEnabled = settings.QuietMode = settings.CheckComponentUpdates = false;
        settings.InterfaceMotion = !args.Contains("--reduced-motion");
        settings.KillSwitchEnabled = settings.HttpsInspection = false;
        settings.AutoServer = settings.AutoZapret = settings.WindowsStartup = false;
        settings.LastConnectedProfileId = store.Profiles.FirstOrDefault()?.Id ?? "";
        store.Save();

        Application app = (args.Contains("--paste") || args.Contains("--journal")) ? new Application() : new App();
        app.ShutdownMode = ShutdownMode.OnMainWindowClose;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Tunnelito;component/Theme.xaml") });
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var window = new MainWindow();
        app.MainWindow = window;
        var output = Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(output);
        string scenario = args.Contains("--notify-only") ? "notify-only" : args.Contains("--failover") ? "failover" : configured ? "configured" : "welcome";
        window.Loaded += async (_, _) =>
        {
            try
            {
                if (args.Contains("--hover-layer"))
                {
                    typeof(MainWindow).Assembly.GetType("Tunnelito.ButtonHoverOutline")!
                        .GetMethod("Initialize", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, null);
                    var button = (Button)window.FindName("WelcomeFileButton");
                    var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(button);
                    button.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                    { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
                    if (!button.IsVisible || layer?.GetAdorners(button)?.Any(a=>a.GetType().Name=="ButtonHoverOutline") != true)
                        throw new Exception("Open file button did not receive a hover outline.");
                    Console.WriteLine("PASS Open file hover outline");
                }
                else if(args.Contains("--journal")) await CheckJournal(window,output);
                else if (args.Contains("--paste")) await CheckPaste(window,output);
                else if (scenario is "notify-only" or "failover") await CheckFailover(window, output, scenario == "notify-only");
                else await CheckWindow(window, output, scenario, configured);
                Console.WriteLine("PASS " + scenario);
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                File.WriteAllText(Path.Combine(output, scenario + "-failure.txt"), ex.ToString());
                app.Shutdown(1);
            }
        };
        return app.Run(window);
    }

    static async Task CheckPaste(MainWindow window,string output)
    {
        if(Environment.UserName!="LabUser" || Environment.GetEnvironmentVariable("TUNNELITO_LAB")!="VirtualBox")
            throw new InvalidOperationException("Run in VirtualBox only");
        await Task.Delay(900);
        var paste=(Button)window.FindName("WelcomePaste");
        if(!paste.IsVisible || !paste.IsEnabled)throw new Exception("Unavailable welcome button");
        var path=Path.Combine(output,"paste.txt");
        string link="vless://11111111-1111-4111-8111-111111111111@192.0.2.1:443?security=none&type=tcp#Demo";
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        bool preview=false;
        timer.Tick+=(_,_)=>{
            foreach(var dialog in Application.Current.Windows.OfType<Window>().Where(w=>w.Owner==window && w.IsVisible).ToArray())
            {
                File.AppendAllText(path,dialog.GetType().Name+"\n");
                if(dialog is ImportWindow && !preview)
                {
                    preview=true;
                    var add=((DockPanel)dialog.Content).Children.OfType<StackPanel>()
                        .SelectMany(p=>p.Children.OfType<Button>()).Single(b=>b.IsDefault);
                    add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else dialog.Close();
            }
        };
        timer.Start();
        try
        {
            var hint=(TextBlock)window.FindName("WelcomeHint");
            Clipboard.Clear();
            paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(150);
            if(!hint.IsVisible || !hint.Text.Contains("пуст") || !paste.IsEnabled)throw new Exception("No empty clipboard hint");
            Clipboard.SetText("https://");
            paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(200);
            if(!hint.Text.Contains("Не удалось") || !paste.IsEnabled)throw new Exception("No retry");
            Clipboard.SetText("happ://crypt5/dummy");
            paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(200);
            if(!hint.Text.Contains("HTTPS") || !paste.IsEnabled)throw new Exception("No protected link guidance");
            var data=new DataObject();
            data.SetText("v2raytun://import/"+Uri.EscapeDataString(link));
            data.SetImage(BitmapSource.Create(2,2,96,96,PixelFormats.Bgra32,null,new byte[16],8));
            Clipboard.SetDataObject(data);
            paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(650);
            if(!preview)throw new Exception("No profile preview");
            if(paste.IsVisible || !((FrameworkElement)window.FindName("OrbitConnectionControls")).IsVisible ||
                !new Store(Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR")!).Profiles.Any(p=>p.Name=="Demo"))
                throw new Exception("Imported server not saved or welcome still visible");
            File.AppendAllText(path,"PASS empty, invalid URL, text plus image, preview, saved profile, server controls");
        }
        finally{timer.Stop();Clipboard.Clear();}
    }

    static async Task CheckFailover(MainWindow window, string output, bool notifyOnly)
    {
        if (Environment.UserName != "LabUser" || Environment.GetEnvironmentVariable("TUNNELITO_LAB") != "VirtualBox")
            throw new InvalidOperationException("Run in VirtualBox only");
        var workspace = (Workspace)((ContentControl)window.FindName("BackendHost")).Content;
        var store = workspace.ModernStore;
        var session = workspace.ModernSession;
        var message = (TextBlock)window.FindName("HealthMessage");
        var core = Directory.GetFiles(@"C:\Program Files\Tunnelito\bundled-cores", "sing-box.exe", SearchOption.AllDirectories).Single();
        store.Settings.Engines["sing-box"] = core;
        store.Settings.Connection = new(false, false, 28973);
        store.Settings.DiscordSplit = false;
        Profile Make(string name, string route) => new() {
            Name = name, Executable = core, Core = "sing-box", ProxyUri = "http://127.0.0.1:28973",
            Config = """{"inbounds":[{"type":"mixed","listen":"127.0.0.1","listen_port":28973}],"outbounds":[{"type":"ROUTE","tag":"proxy"}]}""".Replace("ROUTE",route)
        };
        bool crash = Environment.GetCommandLineArgs().Contains("--crash");
        var first = Make("Lab A", "block");
        var second = Make("Lab B", "direct");
        async Task Verify(bool expectDirect)
        {
            var proxy = session.ActiveProxy ?? throw new Exception("Missing proxy");
            using var monitor = new ConnectionMonitor();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            async Task<List<ConnectionRow>> Read() => await monitor.Read(session.ActiveRuntimeConfig, false, [], timeout.Token);
            var before = (await Read()).Select(x => x.Id).ToHashSet();
            using var client = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler {
                UseProxy = true, Proxy = new System.Net.WebProxy(proxy),
                AllowAutoRedirect = false, UseCookies = false
            });
            using var response = await client.GetAsync("https://www.cloudflare.com/cdn-cgi/trace",
                System.Net.Http.HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            var row = (await Read()).FirstOrDefault(x => !before.Contains(x.Id) && x.Host == "www.cloudflare.com");
            if (row == null) throw new Exception("Missing HTTPS flow");
            Console.WriteLine($"HTTPS {(int)response.StatusCode} outbound {row.Outbound}");
            var tag = row.Outbound;
            var routes = JsonTools.Object(session.ActiveRuntimeConfig)["outbounds"]!.AsArray();
            if (!routes.Any(x => JsonTools.Text(x?["tag"]) == tag &&
                JsonTools.Text(x?["type"]) == (expectDirect ? "direct" : "vless")))
                throw new Exception("Unexpected outbound");
        }
        bool remote = Environment.GetCommandLineArgs().Contains("--remote-lab");
        bool fixture = Environment.GetCommandLineArgs().Contains("--local-vless");
        System.Diagnostics.Process? peer = null;
        string? peerConfig = null;
        if (fixture)
        {
            var id = Guid.NewGuid().ToString();
            peerConfig = Path.Combine(store.Folder, "lab-peer.json");
            File.WriteAllText(peerConfig, System.Text.Json.JsonSerializer.Serialize(new {
                inbounds = new[] { new { type = "vless", listen = "127.0.0.1", listen_port = 28975, users = new[] { new { uuid = id } } } },
                outbounds = new[] { new { type = "direct" } }
            }));
            second = ImportParser.Parse($"vless://{id}@127.0.0.1:28975?type=tcp&security=none&encryption=none#Lab").Profile;
            second.Executable = core;
            second.Tun = second.SystemProxy = false;
            second.LocalPort = 28973;
            store.Settings.SharedQuickRoutes = [];
        }
        else if (remote)
        {
            if (notifyOnly || crash || Environment.GetCommandLineArgs().Contains("--cycle"))
                throw new InvalidOperationException("Run remote failover separately");
            second = ImportParser.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "lab-profile.txt"))).Profile;
            if (!second.Managed || second.Core != "sing-box" || second.Host != Environment.GetEnvironmentVariable("TUNNELITO_LAB_SERVER") || second.Port != 443)
                throw new InvalidOperationException("Unexpected lab endpoint");
            second.Name = "FI Lab";
            second.Executable = core;
            second.Tun = second.SystemProxy = false;
            second.LocalPort = 28973;
            store.Settings.SharedQuickRoutes = [];
            Console.WriteLine("PASS imported FI");
        }
        store.Profiles.Add(first);
        store.Profiles.Add(second);
        if (notifyOnly)
        {
            first.Config = first.Config.Replace("\"block\"", "\"socks\",\"server\":\"127.0.0.1\",\"server_port\":28974");
            if (store.Settings.BackupProfileId != "") throw new Exception("Unexpected default backup");
        }
        else store.Settings.BackupProfileId = second.Id;
        if (!workspace.ModernSelect(first)) throw new Exception("select");
        try
        {
            if ((remote || fixture) && Environment.GetCommandLineArgs().Contains("--soak"))
            {
                store.Settings.BackupProfileId = "";
                if (fixture)
                {
                    peer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(core) {
                        UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "run", "-c", peerConfig! }
                    })!;
                    await Task.Delay(1500);
                    if (peer.HasExited) throw new Exception("Local VLESS failed");
                    Console.WriteLine($"Local VLESS peer PID {peer.Id}");
                }
                if (!workspace.ModernSelect(second)) throw new Exception("Lab selection");
                await session.SwitchProfile(second);
                var process = session.Proxy ?? throw new Exception("No core");
                var expected = second;
                async Task<bool> Probe()
                {
                    if (!session.ProxyRunning || session.Proxy != process || session.ActiveProfile?.Id != expected.Id ||
                        session.ActiveProxy is not Uri uri) throw new Exception("Core or profile changed");
                    async Task<bool> Test(string url, int status)
                    {
                        try
                        {
                            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                            var result = await Diagnostics.Https(uri, url, timeout.Token);
                            if (result.Status == status) return true;
                            Report($"Probe {url} HTTP {result.Status}");
                        }
                        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException)
                        {
                            Report($"Probe {url} {ex.GetBaseException().GetType().Name}");
                        }
                        return false;
                    }
                    if (await Test("https://www.gstatic.com/generate_204", 204)) return true;
                    if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) return false;
                    if (await Test("https://www.cloudflare.com/cdn-cgi/trace", 200))
                    {
                        Report("Secondary HTTPS 200");
                        return true;
                    }
                    try
                    {
                        using var plain = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler {
                            UseProxy = false, AllowAutoRedirect = false, UseCookies = false
                        }) { Timeout = TimeSpan.FromSeconds(6) };
                        using var check = await plain.GetAsync("https://www.gstatic.com/generate_204");
                        Report($"Guest direct {(int)check.StatusCode}");
                    }
                    catch (Exception ex) { Report($"Guest direct {ex.GetBaseException().GetType().Name}"); }
                    return false;
                }
                void Report(string line)
                {
                    Console.WriteLine($"{DateTime.UtcNow:O} {line}");
                    Console.Out.Flush();
                }
                async Task RequireHttps()
                {
                    for (int attempt = 1; attempt <= 3; attempt++)
                    {
                        if (await Probe()) return;
                        Report($"RETRY HTTPS {attempt}");
                        await Task.Delay(1500);
                    }
                    throw new Exception("Repeated HTTPS failure");
                }
                await RequireHttps();
                window.WindowState = WindowState.Minimized;
                if (Environment.GetCommandLineArgs().Contains("--stress"))
                {
                    var local = Make("Lab local", "direct");
                    store.Profiles.Add(local);
                    for (int i = 1; i <= 30; i++)
                    {
                        var target = expected = i % 2 == 0 ? second : local;
                        if (!workspace.ModernSelect(target)) throw new Exception("Select failed");
                        var prior = process;
                        await session.SwitchProfile(target);
                        process = session.Proxy ?? throw new Exception("Missing core");
                        if (process == prior || !session.ProxyRunning || session.ActiveProfile?.Id != target.Id ||
                            new Store(store.Folder).Settings.LastConnectedProfileId != target.Id)
                            throw new Exception("Wrong active profile");
                        await RequireHttps();
                        Report($"SWITCH {i} {target.Name} PID {process.Id} HTTPS 204");
                    }
                    for (int i = 1; i <= 50; i++)
                    {
                        bool direct = i % 2 == 1;
                        store.Settings.SharedQuickRoutes = direct ? [new("domain","www.cloudflare.com","@direct",true)] : [];
                        if (await session.ApplyLiveRoutes(second) == null || session.Proxy != process)
                            throw new Exception("Live rule restarted core");
                        for (int attempt = 1; ; attempt++)
                        {
                            try { await Verify(direct); break; }
                            catch (Exception ex) when (attempt < 3 && ex.Message != "Unexpected outbound")
                            {
                                Report($"RETRY rule {i} {ex.GetType().Name}");
                                await Task.Delay(2000);
                            }
                        }
                        Report($"RULE {i} PID {process.Id}");
                    }
                    for (int i = 1; i <= 10; i++)
                    {
                        var prior = process;
                        prior.Kill();
                        await prior.WaitForExitAsync();
                        for (int n=0; n<150 && (session.ProxyRunning || !message.Text.Contains("Ядро VPN остановилось")); n++)
                            await Task.Delay(100);
                        if (session.ProxyRunning || !message.Text.Contains("Ядро VPN остановилось"))
                            throw new Exception("Missing crash notice");
                        await Task.Delay(1300);
                        await session.SwitchProfile(second);
                        process = session.Proxy ?? throw new Exception("No restart");
                        if (process == prior) throw new Exception("Old core");
                        await RequireHttps();
                        Report($"CRASH {i} recovered PID {process.Id} HTTPS 204");
                    }
                }
                var soakOnly = Environment.GetCommandLineArgs().Contains("--soak-only");
                if (soakOnly) Report("Link cycles skipped by --soak-only");
                var firstRound = soakOnly ? 11 : Environment.GetCommandLineArgs().Contains("--resume-link-3") ? 3 : 1;
                for (int round = firstRound; round <= 10; round++)
                {
                    Report($"READY {round} PID {process.Id}");
                    var limit = DateTime.UtcNow.AddMinutes(3);
                    while (System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
                    {
                        if (DateTime.UtcNow > limit) throw new Exception("No link loss");
                        await Task.Delay(500);
                    }
                    if (await Probe()) throw new Exception("Unexpected HTTPS while disconnected");
                    Report($"DOWN {round}");
                    limit = DateTime.UtcNow.AddMinutes(2);
                    while (!await Probe())
                    {
                        if (DateTime.UtcNow > limit)
                        {
                            Report($"FAIL automatic recovery {round}, restarting lab profile");
                            await session.SwitchProfile(second);
                            process = session.Proxy ?? throw new Exception("Restart failed");
                            await RequireHttps();
                            Report($"MANUAL recovery {round} PID {process.Id}");
                            break;
                        }
                        await Task.Delay(3000);
                    }
                    Report($"RECOVERED {round} HTTPS OK PID {process.Id}");
                    await Task.Delay(5000);
                }
                window.WindowState = WindowState.Minimized;
                Report("SOAK START 8h");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                int failed = 0, gaps = 0;
                var previous = watch.Elapsed;
                var previousUtc = DateTime.UtcNow;
                var previousTicks = Environment.TickCount64;
                var period = TimeSpan.FromMinutes(5);
                var duration = TimeSpan.FromHours(8);
                var due = TimeSpan.Zero;
                int samples = 0;
                while (true)
                {
                    while (watch.Elapsed < due)
                    {
                        var remaining = due - watch.Elapsed;
                        if (remaining > TimeSpan.Zero)
                            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(remaining.TotalMilliseconds, 15000)));
                    }
                    var started = watch.Elapsed;
                    var utc = DateTime.UtcNow;
                    var ticks = Environment.TickCount64;
                    var interval = started - previous;
                    if (interval > TimeSpan.FromMinutes(7)) gaps++;
                    Report($"SAMPLE {++samples} elapsedMs {(long)started.TotalMilliseconds} intervalMs {(long)interval.TotalMilliseconds} utcDeltaMs {(long)(utc-previousUtc).TotalMilliseconds} tickDeltaMs {ticks-previousTicks} lateMs {(long)(started-due).TotalMilliseconds}");
                    previous = started;
                    previousUtc = utc;
                    previousTicks = ticks;
                    var good = await Probe();
                    if (!good) failed++;
                    process.Refresh();
                    Report($"HTTPS {(good ? "OK" : "FAIL")} PID {process.Id} coreMB {process.PrivateMemorySize64 / 1048576} appMB {Environment.WorkingSet / 1048576} misses {failed} gaps {gaps}");
                    if (started >= duration) break;
                    // Keep the original cadence, skipping missed slots instead of sending a burst.
                    do { due += period; } while (due <= watch.Elapsed && due < duration);
                }
                if (failed + gaps != 0 || samples < 97)
                    throw new Exception($"Soak incomplete: samples={samples}, failed={failed}, gaps={gaps}");
                Report("PASS 8h");
                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--cycle"))
            {
                store.Settings.BackupProfileId = "";
                if (!workspace.ModernSelect(second)) throw new Exception("select B");
                await session.SwitchProfile(second);
                async Task CheckTraffic()
                {
                    var reply = await Diagnostics.Https(session.ActiveProxy!, "https://www.gstatic.com/generate_204");
                    if (reply.Status != 204 || !session.ProxyRunning || session.ActiveProfile?.Id != second.Id ||
                        new Store(store.Folder).Settings.LastConnectedProfileId != second.Id)
                        throw new Exception("Profile or HTTPS failure " + reply.Status);
                    Console.WriteLine($"PID {session.Proxy!.Id} HTTPS {reply.Status} {reply.Ms} ms");
                }
                void CheckStopped()
                {
                    if (session.ProxyRunning || System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
                        .GetActiveTcpListeners().Any(x => x.Port == 28973)) throw new Exception("Proxy still active");
                }
                await CheckTraffic();
                for (int i = 0; i < 3; i++)
                {
                    int pid = session.Proxy!.Id;
                    var state = workspace.CaptureUpdate();
                    if (!state.Vpn || state.ProfileId != second.Id || state.SelectedProfileId != second.Id ||
                        UpdateRestart.Take(store.Folder, Guid.NewGuid().ToString("N")) != null)
                        throw new Exception("Invalid update state");
                    await session.StopAll();
                    CheckStopped();
                    await workspace.ResumeAfterUpdate(state.Token);
                    if (session.Proxy?.Id == pid || UpdateRestart.Take(store.Folder, state.Token) != null)
                        throw new Exception("Restart or replay failure");
                    await CheckTraffic();
                }
                var running = session.Proxy;
                Console.WriteLine("READY");
                for (int i = 0; i < 175 && !message.Text.Contains("Нет подключения к сети"); i++) await Task.Delay(1000);
                await Task.Delay(1200);
                if (!message.IsVisible || !message.Text.Contains("Нет подключения к сети") ||
                    !((TextBlock)window.FindName("OrbitModeStatus")).Text.Contains("Ожидание сети"))
                    throw new Exception("Missing offline state " + message.Text);
                Console.WriteLine("OFFLINE " + message.Text);
                CaptureHealth(window, output, "offline");
                for (int i = 0; i < 100 && !message.Text.Contains("восстановлено"); i++) await Task.Delay(1000);
                if (running != session.Proxy || !message.Text.Contains("восстановлено"))
                    throw new Exception("Recovery failed " + message.Text);
                await CheckTraffic();
                CaptureHealth(window, output, "cycle");
                await session.StopAll();
                CheckStopped();
                Console.WriteLine("PASS restart, outage, recovery, cleanup");
                return;
            }
            await session.SwitchProfile(first);
            var old = session.Proxy;
            Console.WriteLine("START " + old?.Id);
            if (crash)
            {
                old!.Kill();
                for (int i=0; i<100 && !message.Text.Contains("Ядро VPN остановилось"); i++) await Task.Delay(100);
                if (session.ProxyRunning || !message.IsVisible || !message.Text.Contains("Ядро VPN остановилось"))
                    throw new Exception("No crash notice");
                await Task.Delay(1200);
                CaptureHealth(window, output, "crash");
                await session.SwitchProfile(second);
                if (!session.ProxyRunning || session.ActiveProfile?.Id != second.Id) throw new Exception("Restart failed");
                Console.WriteLine("PASS crash notice and manual restart");
                return;
            }
            if (notifyOnly)
            {
                void CheckSame()
                {
                    if (session.ActiveProfile?.Id != first.Id || session.Proxy != old || !session.ProxyRunning ||
                        new Store(store.Folder).Settings.LastConnectedProfileId != first.Id)
                        throw new Exception("Unexpected change in notification mode");
                }
                for (int i=0; i<155 && !message.Text.Contains("Сервер не изменён"); i++) await Task.Delay(1000);
                CheckSame();
                if (!message.Text.Contains("Сервер не изменён") || !message.IsVisible) throw new Exception("Missing outage notice");
                Console.WriteLine(message.Text);
                await Task.Delay(1500);
                void CheckIndicator(bool offline)
                {
                    var status = (TextBlock)window.FindName("OrbitModeStatus");
                    var indicator = (System.Windows.Shapes.Shape)window.FindName("OrbitIndicator");
                    var expected = offline ? Color.FromRgb(230,185,113) : Color.FromRgb(117,199,147);
                    if (status.Text.Contains("Нет ответа") != offline ||
                        ((SolidColorBrush)indicator.Fill).Color != expected || ((SolidColorBrush)status.Foreground).Color != expected)
                        throw new Exception("Inconsistent status " + status.Text);
                }
                CheckIndicator(true);
                CaptureHealth(window, output, "unavailable");
                var config = Path.Combine(store.Folder, "upstream.json");
                File.WriteAllText(config, second.Config.Replace("28973", "28974"));
                using var upstream = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(core) {
                    UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "run", "-c", config }
                })!;
                try
                {
                    for (int i=0; i<100 && !message.Text.Contains("восстановлено"); i++) await Task.Delay(1000);
                    CheckSame();
                    if (upstream.HasExited || !message.Text.Contains("восстановлено") || !message.IsVisible)
                        throw new Exception("Missing recovery notice");
                    Console.WriteLine(message.Text + " PID " + session.Proxy?.Id);
                    await Task.Delay(1500);
                    CheckIndicator(false);
                    CaptureHealth(window, output, "restored");
                }
                finally { if (!upstream.HasExited) { upstream.Kill(); await upstream.WaitForExitAsync(); } }
                return;
            }
            for (int i=0; i<125 && !message.Text.Contains("HTTPS работает"); i++) await Task.Delay(1000);
            Console.WriteLine(message.Text);
            if (!message.Text.Contains("HTTPS работает") || session.ActiveProfile?.Id != second.Id ||
                session.Proxy == old || !session.ProxyRunning || new Store(store.Folder).Settings.LastConnectedProfileId != second.Id)
                throw new Exception("No verified replacement");
            if (remote)
            {
                await Verify(false);
                var current = session.Proxy;
                foreach (bool bypass in new[] { true, false })
                {
                    store.Settings.SharedQuickRoutes = bypass ? [new("domain","www.cloudflare.com","@direct",true)] : [];
                    if (await session.ApplyLiveRoutes(second) == null || session.Proxy != current)
                        throw new Exception("Live update failed");
                    await Verify(bypass);
                }
                Console.WriteLine("PASS live routes same PID");
                var resume = workspace.CaptureUpdate();
                await session.StopAll();
                await workspace.ResumeAfterUpdate(resume.Token);
                if (!session.ProxyRunning || session.ActiveProfile?.Id != second.Id || session.Proxy == current)
                    throw new Exception("Restore failed");
                await Verify(false);
                Console.WriteLine("PASS remote recovery");
            }
            CaptureHealth(window, output, "failover");
        }
        finally
        {
            try { await session.StopAll(); }
            finally
            {
                if (peer is { HasExited:false }) { peer.Kill(); await peer.WaitForExitAsync(); }
                peer?.Dispose();
            }
        }
    }

    static async Task CheckJournal(MainWindow window,string output)
    {
        window.Width=1000; window.Height=680;
        await Task.Delay(350);
        var workspace=(Workspace)((ContentControl)window.FindName("BackendHost")).Content;
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        typeof(MainWindow).GetMethod("OpenSettingsDetail",flags)!.Invoke(window,[6,"Обновления",new Button(),new RoutedEventArgs()]);
        var status=(TextBlock)workspace.FindName("XrayUpdateStatus");
        status.Text=(string)typeof(Workspace).GetMethod("UpdateIssue",flags)!.Invoke(workspace,["Xray","Профиль «NL Netherlands». Ядро отклонило конфигурацию. Проверь профиль в разделе «Подписки и профили»."])!;
        ((TextBlock)workspace.FindName("UpdatesStatus")).Text="Ошибок при проверке и установке — 1.";
        await Task.Delay(400);
        var button=(Button)((DockPanel)status.Parent).Children[0];
        if(!button.IsVisible)throw new Exception("Missing journal action");
        CaptureHealth(window,output,"updates-error");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(350);
        var journal=(TextBox)window.FindName("Journal");
        if(!journal.IsVisible || !journal.Text.Contains("NL Netherlands") || ((TextBox)window.FindName("JournalQuery")).Text!="Xray")
            throw new Exception("Missing filtered error");
        CaptureHealth(window,output,"journal");
        var archive=(CheckBox)window.FindName("JournalHistory");
        archive.IsChecked=true;
        archive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(int i=0;i<100 && !archive.IsEnabled;i++)await Task.Delay(30);
        if(!journal.Text.Contains("NL Netherlands"))throw new Exception("Missing archived error");
        var errors=(CheckBox)window.FindName("ErrorsOnly");
        errors.IsChecked=true;
        errors.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!journal.Text.Contains("NL Netherlands"))throw new Exception("Missing error after filtering");
        ((TextBox)window.FindName("JournalQuery")).Text="no-such-component";
        if(journal.Text.Length!=0)throw new Exception("Search retained previous rows");
    }
    static void CaptureHealth(MainWindow window, string output, string name){
            window.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
            bmp.Render(window);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(Path.Combine(output,name + ".png"));
            png.Save(stream);
    }
    static async Task CheckWindow(MainWindow window, string output, string scenario, bool configured)
    {
        T Find<T>(string name) where T : FrameworkElement => window.FindName(name) as T ?? throw new Exception($"Missing {name}");
        void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
        void Visible(string name, bool expected = true) => Assert(Find<FrameworkElement>(name).IsVisible == expected, $"Unexpected visibility of {name}");
        void Click(Button button)
        {
            Assert(button.IsEnabled && button.IsVisible && button.IsHitTestVisible, $"Unavailable button {button.Name}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
        }
        void Capture(string name)
        {
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, "first10-" + name + ".png"));
            png.Save(stream);
        }

        async Task FollowTransition(Button button, string target)
        {
            var view = Find<FrameworkElement>(target);
            var samples = new HashSet<double>();
            var frames = new List<long>();
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            void Sample(object? sender, EventArgs e)
            {
                frames.Add(elapsed.ElapsedMilliseconds);
                if (view.IsVisible && view.Opacity > 0 && view.Opacity < 1)
                    samples.Add(Math.Round(view.Opacity, 4));
            }
            CompositionTarget.Rendering += Sample;
            try
            {
                Click(button);
                if (Environment.GetCommandLineArgs().Contains("--reduced-motion"))
                {
                    Assert(view.IsVisible && view.Opacity == 1, "Reduced motion navigation delayed");
                    return;
                }
                for (int i = 0; i < 80 && (!view.IsVisible || view.Opacity < 1 || samples.Count == 0); i++) await Task.Delay(25);
                Console.WriteLine("Frame times ms " + string.Join(",", frames));
                Console.WriteLine($"Motion {target}: {samples.Count} intermediate opacity values, Windows animation={SystemParameters.ClientAreaAnimation}");
                Assert(view.IsVisible && view.Opacity == 1 && samples.Count >= 2, "Missing transition frames " + target);
            }
            finally { CompositionTarget.Rendering -= Sample; }
        }
        void CheckHome()
        {
            Visible("OrbitWelcome", !configured);
            Visible("WelcomeMenu", !configured);
            Visible("OrbitSidebar", configured);
            Visible("OrbitServerTools", configured);
            Visible("OrbitConnectionControls", configured);
            if (configured) return;
            foreach (var id in new[] { "WelcomeMenu", "WelcomePaste", "WelcomeQr", "WelcomeFileButton" })
            {
                var button = Find<Button>(id);
                var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), window);
                var target = window.InputHitTest(center) as DependencyObject;
                Assert(button.IsEnabled && target != null && (button == target || button.IsAncestorOf(target)), $"Obscured {id}");
            }
        }

        if (Environment.GetCommandLineArgs().Contains("--update-dialog"))
        {
            void SaveNotice(Window popup, string name)
            {
                popup.UpdateLayout();
                var root = (FrameworkElement)popup.Content;
                var bitmap = new RenderTargetBitmap((int)popup.ActualWidth, (int)popup.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                var drawing = new DrawingVisual();
                using (var dc = drawing.RenderOpen())
                {
                    var rect = new Rect(0,0,popup.ActualWidth,popup.ActualHeight);
                    dc.DrawRectangle(popup.Background,null,rect);
                    dc.DrawRectangle(new VisualBrush(root),null,new Rect(root.TranslatePoint(new Point(),popup),root.RenderSize));
                }
                bitmap.Render(drawing);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(output,name+".png"));
                encoder.Save(stream);
            }
            var host = (Workspace)Find<ContentControl>("BackendHost").Content;
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var notify = typeof(MainWindow).GetMethod("NotifyDesktop",flags)!;
            notify.Invoke(window,new object[]{"Доступна версия 2.0.0","Открой Tunnelito, чтобы обновиться сейчас или позже.",new SolidColorBrush(Color.FromRgb(117,199,147))});
            await Task.Delay(650);
            var toast = Application.Current.Windows.OfType<Window>().Single(w => w.GetType().Name == "DesktopNotice");
            Assert(!toast.ShowActivated && !toast.ShowInTaskbar,"Notification steals focus");
            SaveNotice(toast,"desktop-notice");
            var close = ((DockPanel)((Border)((Grid)toast.Content).Children[0]).Child).Children.OfType<Button>().Single();
            Click(close);
            Assert(!toast.IsVisible,"Notification did not close");
            Console.WriteLine("PASS themed desktop notification");
            var field = typeof(Workspace).GetField("appRelease", flags)!;
            var canOffer = typeof(Workspace).GetProperty("CanOfferUpdate", flags)!;
            var mock = new AppRelease(AppUpdates.DefaultRepository, "2.0.0", "Tunnelito", "Теперь можно проверить серверы одной группы. Нажми на её название в списке слева.", "",
                new UpdateFile("test.exe", "https://example.invalid", 1, ""), true);
            var timer=(DispatcherTimer)typeof(Workspace).GetField("updateTimer",flags)!.GetValue(host)!;
            int probes=0,reads=0;
            Func<CancellationToken,Task<string?>> latest=_=>{ probes++; return Task.FromResult<string?>(mock.Version); };
            Func<CancellationToken,Task<AppRelease>> fetch=_=>{ reads++; return Task.FromResult(mock); };
            Task Poll()=> (Task)typeof(Workspace).GetMethod("PollReleaseCore",flags)!.Invoke(host,
                new object[]{CancellationToken.None,true,latest,fetch})!;
            await Poll();
            Assert(probes==0,"Disabled update check");
            host.ModernStore.Settings.CheckComponentUpdates=true;
            timer.Start();
            try { await Poll(); await Poll(); }
            finally { timer.Stop(); host.ModernStore.Settings.CheckComponentUpdates=false; }
            Assert(probes==1 && reads==1,"Automatic release detection and throttle");
            Console.WriteLine("PASS background release discovery, disabled setting and activation throttle");
            Assert((bool)canOffer.GetValue(host)!, "No offer");
            bool shown = false;
            _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<AppUpdateConsentWindow>().SingleOrDefault();
                if (dialog == null) return;
                SaveNotice(dialog,"update-notice");
                var actions = ((DockPanel)dialog.Content).Children.OfType<StackPanel>().Single();
                shown = actions.Children.OfType<Button>().Any(b => Equals(b.Content, "Обновить"));
                Click(actions.Children.OfType<Button>().Single(b => Equals(b.Content, "Позже")));
            }));
            typeof(Workspace).GetMethod("OfferUpdate", flags)!.Invoke(host, new object[] { window });
            Assert(shown && !(bool)canOffer.GetValue(host)!, "Later did not suppress this release");
            field.SetValue(host, mock with { Version = "2.0.1" });
            Assert((bool)canOffer.GetValue(host)!, "New release was suppressed");
            field.SetValue(host, null);
            Console.WriteLine("PASS update prompt, defer, newer version");
        }
        if (Environment.GetCommandLineArgs().Contains("--wire"))
        {
            var glyph = new RouteMark { Width = 96, Height = 96, HorizontalAlignment=HorizontalAlignment.Left, VerticalAlignment=VerticalAlignment.Top };
            var test = new Window { Content = glyph, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, Owner = window };
            test.Show();
            glyph.SetState(true, false);
            await Task.Delay(150);
            glyph.SetState(false, true);
            await Task.Delay(850);
            var bitmap = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
                context.DrawRectangle(new VisualBrush(glyph) { ViewboxUnits=BrushMappingMode.Absolute, Viewbox=new Rect(0,0,96,96) }, null, new Rect(0,0,96,96));
            bitmap.Render(drawing);

            var pixels = new byte[96 * 96 * 4];
            bitmap.CopyPixels(pixels, 384, 0);
            foreach (var (x,y) in new[] { (15,69), (48,48), (81,27) })
            {
                int i = 4 * (y * 96 + x);
                Assert(pixels[i+1] > pixels[i+2] + 45, "Route mark is not green");
            }
            var encoding = new PngBitmapEncoder();
            encoding.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(output, "wire.png"))) encoding.Save(stream);
            glyph.SetState(false, false);
            test.Close();
            Console.WriteLine("PASS both nodes and connecting wire green");
        }
        var versionButton = Find<Button>("VersionButton");
        var overlay = Find<Grid>("ChangesOverlay");
        await Task.Delay(350);
        Assert(Find<TextBlock>("BuildVersion").Text == AppUpdates.CurrentVersion, "Version mismatch");
        Click(versionButton);
        Assert(overlay.IsVisible && !Find<Border>("Shell").IsEnabled, "Modal did not block background");
        if (Environment.GetCommandLineArgs().Contains("--reduced-motion"))
            Assert(!overlay.HasAnimatedProperties, "Motion is disabled");
        await Task.Delay(330);
        Capture("changes");
        Click(Find<Button>("AboutSwitch"));
        await Task.Delay(180);
        Capture("about-info");
        Click(Find<Button>("AboutSwitch"));
        await Task.Delay(180);
        Assert(Find<StackPanel>("ReleaseHistory").IsVisible, "History back");
        Click(Find<Button>("ChangesClose"));
        Assert(versionButton.IsEnabled && !overlay.IsHitTestVisible, "Navigation must resume immediately");
        for (int i = 0; i < 40 && overlay.IsVisible; i++) await Task.Delay(50);
        Assert(!overlay.IsVisible && versionButton.IsEnabled, "Modal failed to restore navigation");
        await Task.Delay(750);
        CheckHome();
        Capture(scenario);
        if (Environment.GetCommandLineArgs().Contains("--layout-matrix"))
        {
            foreach (var scale in new[] { 1d, 1.25, 1.5, 1.75 })
            {
                // Match startup sizing on a monitor with a smaller logical work area.
                var workWidth = Math.Floor(1920 / scale);
                var workHeight = Math.Floor(1000 / scale);
                window.MinWidth = Math.Min(1000, workWidth - 32);
                window.MinHeight = Math.Min(680, workHeight - 32);
                window.Width = Math.Min(1380, workWidth - 32);
                window.Height = Math.Min(900, workHeight - 32);
                await Task.Delay(350);
                window.UpdateLayout();
                CheckHome();
                var id = configured ? "OrbitConnectionControls" : "WelcomePaste";
                var control = Find<FrameworkElement>(id);
                var rect = control.TransformToAncestor(window).TransformBounds(new Rect(control.RenderSize));
                Assert(rect.Top >= -1 && rect.Bottom <= window.ActualHeight + 1 &&
                       rect.Left >= -1 && rect.Right <= window.ActualWidth + 1, $"Clipped {id} {scale}: {rect}");
                if(configured)
                {
                    var nav=Find<StackPanel>("Navigation");
                    var bottom=(StackPanel)nav.Parent;
                    var tools = Find<StackPanel>("OrbitServerTools");
                    Assert(!tools.Children.OfType<Button>().Any(),"Action above server list");
                    var actions = new[]{Find<Button>("ServerActions")};
                    Assert(actions.All(b=>bottom.IsAncestorOf(b) && b.IsVisible),"Server actions outside bottom menu");
                    foreach(var b in nav.Children.OfType<Button>().Concat(bottom.Children.OfType<Button>()).Concat(actions).Where(b=>b.IsVisible))
                    {
                        var center=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),window);
                        var hit=window.InputHitTest(center) as DependencyObject;
                        Assert(hit!=null && (hit==b || b.IsAncestorOf(hit)), $"Hidden navigation {b.Content} at {scale}");
                    }
                    var list=(ScrollViewer)Find<ScrollViewer>("ServerListScroll");
                    Assert(list.ViewportHeight>=96,$"Server list clipped at {scale}");
                }
                Capture(scenario + "-layout-" + (int)(100*scale));
                Assert(window.ActualHeight * scale <= 1002, $"Window exceeds work area at {scale}");
                Console.WriteLine($"PASS {scenario} logical work area {window.ActualWidth} x {window.ActualHeight} at {scale:P0}");
            }
            return;
        }
        if (configured)
        {
            window.WindowState = WindowState.Minimized;
            await Task.Delay(7500);
            window.WindowState = WindowState.Normal;
            await Task.Delay(850);
            CheckHome();
            Capture("restored");
        }
        window.Width = 1000;
        window.Height = 680;
        await Task.Delay(400);
        CheckHome();
        Capture(scenario + "-small");
        if (!configured)
        {
            Click(Find<Button>("WelcomeMenu"));
            Visible("Navigation");
            Visible("OrbitServerSearch", false);
            Visible("OrbitServerTree", false);
            Capture("menu");
        }
        var profiles = Find<StackPanel>("Navigation").Children.OfType<Button>().Single(b => b.Tag?.ToString() == "1");
        await FollowTransition(profiles,"ProfilesPage");
        Visible("ProfilesPage");
        Visible("Navigation");
        var rows = Find<StackPanel>("ProfileRows");
        Assert(rows.Children.Count == (configured ? 5 : 0), "Unexpected profile count");
        Visible("OrbitNoProfiles", !configured);
        Visible("OrbitProfileFilters", configured);
        if (configured)
        {
            var sort = Find<ComboBox>("ProfileSortChoice");
            var probe = Find<Button>("ProfileProbeButton");
            Rect Bounds(FrameworkElement element) => new Rect(element.TranslatePoint(new Point(), window), element.RenderSize);
            Assert(!Bounds(sort).IntersectsWith(Bounds(probe)), "Latency control overlaps sorting");
        }
        await Task.Delay(350);
        if (configured)
        {
            var actions=Find<Button>("ServerActions");
            Click(actions);
            await Task.Delay(400);
            var menu=Find<Border>("ServerActionPanel");
            var sidebar=Find<Border>("OrbitSidebar");
            var origin=menu.TranslatePoint(new Point(),sidebar);
            Assert(menu.IsVisible && origin.X>=0 && origin.Y>=0 && origin.X+menu.ActualWidth<=sidebar.ActualWidth &&
                Math.Abs(menu.ActualWidth-actions.ActualWidth)<1,"Inline actions fit sidebar");
            Capture("server-actions");
            Click(actions);
            Assert(!menu.IsVisible,"Actions close on second click");
        }
        Capture(scenario + "-profiles");
        if (configured)
        {
            await Task.Delay(500); // let the PNG capture finish rendering
            var settingsButton=Find<Button>("OrbitSettingsButton");
            var panel=Find<Border>("OrbitSettingsDrawer");
            double Offset()=>((TranslateTransform)panel.RenderTransform).X;
            var samples=new List<double>();
            void SampleDrawer(object? sender,EventArgs e)=>samples.Add(Offset());
            Click(settingsButton);
            bool reduced=Environment.GetCommandLineArgs().Contains("--reduced-motion");
            Assert(Math.Abs(Offset()-(reduced?0:panel.Width))<1,"Drawer starts at viewport edge");
            CompositionTarget.Rendering+=SampleDrawer;
            try { for(int i=0;i<80 && Offset()!=0;i++) await Task.Delay(25); }
            finally { CompositionTarget.Rendering-=SampleDrawer; }
            var frames=samples.Where(x=>x>0 && x<panel.Width).Distinct().ToArray();
            Console.WriteLine("Drawer positions: "+string.Join(",",frames.Select(x=>Math.Round(x))));
            Assert(panel.IsVisible && Offset()==0 && (reduced ? frames.Length==0 :
                frames.Length>=3 && frames.SequenceEqual(frames.OrderByDescending(x=>x))),"Continuous drawer opening");
            Click(settingsButton);
            for(int i=0;i<60 && Offset()==0;i++) await Task.Delay(10);
            double midway=Offset();
            Assert(reduced || (midway>0 && midway<panel.Width),"Reverse during close");
            Click(settingsButton);
            Console.WriteLine($"Reverse {midway} => {Offset()}");
            Assert(reduced || Math.Abs(Offset()-midway)<1,"Reversal must preserve current position");
            for(int i=0;i<80 && Offset()!=0;i++) await Task.Delay(25);
            Assert(panel.IsVisible && Offset()==0 && panel.IsHitTestVisible,"Reopened settings stay visible");
            Click(settingsButton);
            for(int i=0;i<80 && panel.IsVisible;i++) await Task.Delay(25);
            Assert(!panel.IsVisible,"Drawer fully closed");
            Console.WriteLine("PASS profiles drawer, reversal and close");
        }
        await FollowTransition(Find<Button>("HomeNav"),"OrbitHome");
        Visible("OrbitHome");
        if (!configured) Click(Find<Button>("WelcomeMenu"));
        Click(Find<Button>("OrbitSettingsButton"));
        await Task.Delay(400);
        Visible("OrbitSettingsDrawer");
        Capture("settings");
        if (configured)
        {
            var categories = (StackPanel)Find<StackPanel>("SettingsPage").Children[0];
            Click(categories.Children.OfType<Button>().Single(b =>
                ((TextBlock)((StackPanel)((Grid)b.Content).Children[0]).Children[0]).Text.Contains("автоматика")));
            var choice = Find<ComboBox>("BackupServer");
            Visible("BackupServer");
            Assert(choice.SelectedIndex == 0 && choice.Items.Count == 6, "Unexpected failover defaults");
            var workspace = (Workspace)Find<ContentControl>("BackendHost").Content;
            var health = new ServerHealth();
            foreach (bool ok in new[]{ false, false, true, false, false })
                Assert(health.Record(ok) == HealthChange.None, "Premature failover");
            Assert(health.Record(false) == HealthChange.Lost, "Missed outage");
            Assert(health.Record(false) == HealthChange.None, "Repeated failover");
            Assert(health.Record(true) == HealthChange.Restored, "Missed recovery");
            Assert(health.Record(true) == HealthChange.None, "Repeated recovery");
            health.Record(false);
            health.Record(false);
            Assert(health.SuspendForNetwork() && !health.SuspendForNetwork(), "Duplicate network outage");
            Assert(health.Unavailable && health.Record(false) == HealthChange.None, "Premature backup after outage");
            Assert(health.Record(true) == HealthChange.Restored && !health.Unavailable, "Link recovery missed");
            health.MarkUnavailable();
            Assert(health.Record(false) == HealthChange.None && health.Record(true) == HealthChange.Restored, "Backup state");
            choice.SelectedIndex = 2;
            Assert(choice.SelectedItem.ToString()!.StartsWith("SE Sweden"), "Internal ID displayed");
            Assert(new Store(workspace.ModernStore.Folder).Settings.BackupProfileId == workspace.ModernStore.Profiles[1].Id, "Backup not saved");
            await Task.Delay(350);
            Capture("backup");
            choice.SelectedIndex = 0;
            Assert(new Store(workspace.ModernStore.Folder).Settings.BackupProfileId == "", "Cannot disable failover");
        }
        Click(Find<Button>("SettingsClose"));
        var drawer = Find<FrameworkElement>("OrbitSettingsDrawer");
        Assert(!drawer.IsHitTestVisible, "Closing settings should release input immediately");
        for (int i = 0; i < 30 && drawer.IsVisible; i++) await Task.Delay(25);
        await Task.Delay(400);
        Visible("OrbitSettingsDrawer", false);
        CheckHome();
        if (configured) return;

        var backend = (Workspace)Find<ContentControl>("BackendHost").Content;
        var original = backend.ModernStore.Profiles.Single();
        var profile = new Profile { Name = "SE Sweden", Config = "{}", SubscriptionGroup = "Для проверки" };
        backend.ModernStore.Profiles.Add(profile);
        await Task.Delay(750);
        Visible("OrbitWelcome", false);
        Visible("OrbitSidebar");
        Assert(!Find<Button>("OrbitTun").IsEnabled, "Starter cannot be used as VPN");
        Assert(backend.ModernSelect(profile), "Selecting test profile failed");
        await Task.Delay(750);
        Assert(Find<TextBlock>("OrbitSelectedName").Text == profile.Name, "Selected server did not refresh");
        Assert(Find<StackPanel>("OrbitServerTree").Children.Count == 1, "Starter group leaked into sidebar");
        await FollowTransition(profiles,"ProfilesPage");
        Assert(rows.Children.Count == 1, "Starter row leaked into profiles");
        await FollowTransition(Find<Button>("HomeNav"),"OrbitHome");
        Assert(backend.ModernSelect(original), "Cannot reset test selection");
        backend.ModernStore.Profiles.Remove(profile);
        await Task.Delay(750);
        Assert(backend.ModernStore.Profiles.Single() == original, "Starter data unexpectedly changed");
        CheckHome();
    }
}
