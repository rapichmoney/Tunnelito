using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Tunnelito;
using Status = Tunnelito.MullvadLabSession.Status;

internal static partial class Program
{
    sealed class TestWorker(TunBypass.Request request, Action<Status> report) : ITunBypassWorker
    {
        internal readonly Action<Status> Report = report;
        internal readonly TunBypass.Request Request = request;
        internal int Stops;
        internal Task? Hold;
        public async Task Stop()
        {
            Stops++;
            if (Hold != null) await Hold;
        }
    }

    static string Runtime(string name, bool enabled = true) => JsonSerializer.Serialize(new
    {
        inbounds = new[] { new { type = "tun", auto_route = enabled, interface_name = name } }
    });

    static async Task Integration()
    {
        var path = Path.Combine(folder, "tun-bypass.json");
        var workers = new List<TestWorker>();
        var app = Environment.ProcessPath!;
        var alt = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var wasRunning = ServiceExists();
        using var core = Process.GetCurrentProcess();
        TunBypass Open() => new(path, Write, start: (request, report) =>
        {
            workers.Add(new TestWorker(request, report));
            return workers.Last();
        });
        var bypass = Open();
        Assert(!bypass.Enabled && !File.Exists(path), "Нет автоматических исключений в новом профиле");
        await bypass.Connected("sing-box", Runtime("Tunnelito-1"), core, false);
        Assert(workers.Count == 0, "При выключенном обходе процесс не запускается");
        await bypass.Disconnected();
        await bypass.Save(true, [app, app.ToUpperInvariant()]);
        Assert(bypass.Paths.Count == 1 && bypass.State.State == "waiting", "Дубликаты удалены, до подключения обход не запущен");
        bypass = Open();
        Assert(bypass.Enabled && bypass.Paths.SequenceEqual([app]), "Состояние и полный путь сохраняются после перезапуска");
        await bypass.Connected("Xray", Runtime("Tunnelito-X"), core, false);
        await bypass.Connected("sing-box", Runtime("Tunnelito-2", false), core, false);
        await bypass.Connected("sing-box", "{}", core, false);
        Assert(workers.Count == 0, "Xray, прокси и TUN без auto_route не активируют драйвер");
        await bypass.Connected("sing-box", Runtime("Tunnelito-3"), core, true);
        Assert(bypass.State.State == "guard" && workers.Count == 0, "При защите VPN запуск не запрошен");
        await bypass.GuardChanged(false);
        var first = workers.Single();
        Assert(first.Request.Owner == new TunBypass.Tunnel("Tunnelito-3", core.Id, core.StartTime.ToUniversalTime().Ticks),
            "Проверка имени интерфейса, PID и момента запуска ядра");
        Assert(first.Request.Applications.SequenceEqual([app]), "В рабочий процесс попал только выбранный EXE");
        first.Report(new Status("active", "active", ""));
        await bypass.Disconnected(core.Id + 1);
        Assert(first.Stops == 0 && bypass.State.State == "active", "Завершение старого ядра не сняло актуальное правило");
        await bypass.GuardChanged(true);
        Assert(first.Stops == 1 && bypass.State.State == "guard" && bypass.Enabled, "Защита остановила обход и сохранила список");
        first.Report(new Status("active", "late event", ""));
        Assert(bypass.State.State == "guard", "Запоздалое событие старого процесса отброшено");
        await bypass.GuardChanged(false);
        var second = workers.Last();
        Assert(workers.Count == 2, "После снятия защиты правила возвращаются один раз");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Hold = release.Task;
        var disconnect = bypass.Disconnected(core.Id);
        var start = bypass.Connected("sing-box", Runtime("Tunnelito-4"), core, false);
        Assert(!disconnect.IsCompleted && !start.IsCompleted && second.Stops == 1 && workers.Count == 2,
            "Новое подключение ждёт завершения предыдущего процесса");
        release.SetResult();
        await Task.WhenAll(disconnect, start);
        Assert(workers.Count == 3 && workers.Last().Request.Owner?.Alias == "Tunnelito-4", "Новый адаптер после переподключения");
        await bypass.Save(true, [app, alt]);
        Assert(workers.Count == 4 && workers[2].Stops == 1 && workers[3].Request.Applications.Length == 2, "Смена списка без перезапуска VPN");
        await bypass.Save(true, []);
        Assert(!bypass.Enabled && !Open().Enabled && Open().Paths.Count == 0 && workers.Last().Stops == 1,
            "Удаление последнего EXE сохраняет пустой список и отключает обход");
        await bypass.Save(true, [app]);
        await bypass.Disconnected(core.Id);
        Assert(workers.Last().Stops == 1 && bypass.State.State == "waiting", "При выходе ядра драйвер получает остановку");
        await bypass.Connected("sing-box", Runtime("Tunnelito-5"), core, false);
        Assert(workers.Last().Request.Owner?.Alias == "Tunnelito-5", "Список возвращается на следующем TUN");
        await bypass.Disconnected();
        File.WriteAllText(path, "{");
        var damaged = Open();
        await damaged.Connected("sing-box", Runtime("Tunnelito-6"), core, false);
        Assert(!damaged.Enabled && damaged.State.State == "error" && File.ReadAllText(path) == "{",
            "Повреждённые настройки исключений не активируют обход и не перезаписываются");
        Assert(ServiceExists() == wasRunning, "Модельный тест не менял системную службу");
    }

    static async Task MainWindowTest()
    {
        var data = Path.Combine(folder, "profile");
        Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR", data);
        Environment.SetEnvironmentVariable("TUNNELITO_INLINE_OVERLAY", "1");
        var store = new Store(data);
        var wasRunning = ServiceExists();
        var settings = store.Settings;
        settings.UiMode = "orbit";
        settings.InterfaceMotion = settings.TrayEnabled = settings.QuietMode = settings.CheckComponentUpdates = false;
        settings.KillSwitchEnabled = settings.HttpsInspection = settings.WindowsStartup = settings.AutoServer = settings.AutoZapret = false;
        store.Profiles.Add(new Profile { Name = "Локальный профиль", Config = "{}" });
        store.Save();
        var main = new MainWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -3200, Top = -3200,
            ShowActivated = false, ShowInTaskbar = false
        };
        Application.Current.MainWindow = main;
        static void Press(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        main.Show();
        await Task.Delay(600);
        var nav = (StackPanel)main.FindName("Navigation");
        var routes = nav.Children.OfType<Button>().Single(b => b.Tag?.ToString() == "2");
        Press(routes);
        await Task.Delay(430);
        var page = (StackPanel)main.FindName("AppsPage");
        var manage = Find<Button>(page).Single(b => AutomationProperties.GetAutomationId(b) == "ManageTunBypass");
        Assert(page.IsVisible && manage.IsVisible && manage.ActualWidth > 65, "Кнопка «Обход TUN» видна в маршрутах приложений");
        Save(main, "routes");
        Press(manage);
        await Task.Delay(250);
        var editor = Application.Current.Windows.OfType<MullvadLabWindow>().Single();
        Assert(editor.Owner == main && !editor.Bypass.Enabled, "Встроенное окно открылось без запуска драйвера");
        Exception? pickerFailure = null;
        var pickerCheck = new TaskCompletionSource();
        _ = editor.Dispatcher.BeginInvoke(new Action(async () =>
        {
            RunningExePicker? picker = null;
            try
            {
                picker = Application.Current.Windows.OfType<RunningExePicker>().Single();
                var listing = Find<ListBox>(picker).Single();
                var search = Find<TextBox>(picker).Single();
                for (int i = 0; i < 80 && listing.Items.Count == 0; i++) await Task.Delay(50);
                Assert(listing.Items.Count > 0, "Кнопка открыла список запущенных EXE");
                var name = Path.GetFileName(Environment.ProcessPath!);
                search.Text = name;
                Assert(listing.Items.Cast<ListBoxItem>().Any(item =>
                    Path.GetFileName((string)item.Tag).Equals(name, StringComparison.OrdinalIgnoreCase)),
                    "Поиск нашёл текущий EXE");
                search.Text = Guid.NewGuid().ToString();
                Assert(listing.Items.Count == 0, "Поиск скрывает несовпадения");
            }
            catch (Exception ex) { pickerFailure = ex; }
            finally { picker?.Close(); pickerCheck.SetResult(); }
        }));
        Press(Find<Button>(editor).Single(b => AutomationProperties.GetAutomationId(b) == "AddBypassExe"));
        await pickerCheck.Task.WaitAsync(TimeSpan.FromSeconds(8));
        if (pickerFailure != null) throw pickerFailure;
        var bypass = editor.Bypass;
        if (bypass.Paths.Count == 0) await bypass.Save(false, [Environment.ProcessPath!]);
        Button Toggle() => Find<Button>(editor).Single(b => AutomationProperties.GetAutomationId(b) == "ToggleBypass");
        Press(Toggle());
        await Task.Delay(120);
        Assert(bypass.Enabled && bypass.State.State == "waiting" && File.Exists(Path.Combine(data, "tun-bypass.json")),
            "Кнопка сохраняет список и ожидает TUN своей сессии");
        Save(editor, "editor");
        editor.Close();
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert(bypass.Enabled && bypass.State.State == "waiting", "Закрытие редактора не сбрасывает выбор");
        Press(manage);
        await Task.Delay(180);
        editor = Application.Current.Windows.OfType<MullvadLabWindow>().Single();
        Assert(editor.Bypass == bypass && Toggle().Content?.ToString() == "Остановить обход", "Возврат к той же настройке");
        Press(Toggle());
        Assert(!bypass.Enabled, "Выключение через интерфейс");
        foreach (var b in Find<Button>(editor).Where(b => b.Content?.ToString() == "Убрать").ToArray()) Press(b);
        Assert(!Toggle().IsEnabled && bypass.Paths.Count == 0, "Удаление EXE из редактора");
        editor.Close();
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await Task.Delay(320);
        Assert(manage.IsVisible && manage.ActualWidth > 65, "Кнопка доступна при минимальном размере");
        Save(main, "routes-small");
        Assert(ServiceExists() == wasRunning, "Открытие окна и изменение списка без подключения не затронули драйвер");
        main.Close();
    }
}
