using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tunnelito;

internal static partial class Program
{
    static string folder = "";
    static void Write(string line) =>
        File.AppendAllText(Path.Combine(folder, "run.log"), $"{DateTimeOffset.Now:O} {line}{Environment.NewLine}");
    static bool ServiceExists()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\mullvad-split-tunnel");
        return key != null;
    }
    static void Assert(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Write("PASS " + message);
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T t) yield return t;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }
    static void Save(Window window, string name)
    {
        window.UpdateLayout();
        var body = (FrameworkElement)window.Content;
        int w = (int)Math.Ceiling(body.ActualWidth + body.Margin.Left + body.Margin.Right);
        int h = (int)Math.Ceiling(body.ActualHeight + body.Margin.Top + body.Margin.Bottom);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle(window.Background, null, new Rect(0, 0, w, h));
            ctx.DrawRectangle(new VisualBrush(body), null, new Rect(body.Margin.Left, body.Margin.Top, body.ActualWidth, body.ActualHeight));
        }
        bmp.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var stream = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(stream);
    }

    static async Task Test(string mode)
    {
        bool occupied = mode == "occupied";
        Assert(EngineSession.IsAdmin(), "Права администратора тестового процесса");
        Assert(ServiceExists() == occupied, "Начальное состояние службы Mullvad");
        Assert(!KillSwitch.Armed, "Системный kill switch не включён");
        var network = MullvadInterfaces.Detect();
        var settings = Path.Combine(folder, "bypass.json");
        var w = new MullvadLabWindow(settings)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -3000, Top = -3000,
            ShowActivated = false, ShowInTaskbar = false
        };
        bool closed = false;
        w.Closed += (_, _) => closed = true;
        string Read(string id) => Find<TextBlock>(w).Single(t => AutomationProperties.GetAutomationId(t) == id).Text;
        string Status() => Read("BypassStatus");
        string Detail() => Read("BypassDetail");
        bool Active() => Status() == "Обход TUN включён" && Find<TextBlock>(w).Any(t => t.Text.Contains("подтвердил правило · PID"));
        async Task Until(Func<bool> done, string reason)
        {
            var time = Stopwatch.StartNew();
            while (!done())
            {
                if (time.Elapsed.TotalSeconds > 18)
                    throw new TimeoutException(reason + " · " + (closed ? "закрыто" : Status() + " · " + Detail()));
                await Task.Delay(60);
            }
            Write("PASS " + reason);
        }
        static void Click(Button b)
        {
            if (!b.IsEnabled) throw new InvalidOperationException("Кнопка отключена " + b.Content);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        w.Show();
        try
        {
            await Task.Delay(500);
            if (occupied)
            {
                await Until(() => Status() == "Обход TUN остановлен" && Detail().Contains("уже существует"),
                    "Отказ при занятой службе");
                Assert(ServiceExists(), "Чужая служба осталась без изменений");
                Save(w, "occupied");
                return;
            }
            await Until(Active, "Проверка EXE в драйвере");
            await Task.Delay(300);
            var toggle = Find<Button>(w).Single(b => AutomationProperties.GetAutomationId(b) == "ToggleBypass");
            Assert(Find<TextBlock>(w).Any(t => t.Text == "RiotClientServices.exe"), "Riot в списке по умолчанию");
            Write(Status() + " · " + Detail());
            Write(Find<TextBlock>(w).Single(t => t.Text.Contains("подтвердил правило · PID")).Text);
            Save(w, "active");
            w.Width = w.MinWidth;
            w.Height = w.MinHeight;
            await Task.Delay(200);
            Save(w, "minimum");
            var buttons = Find<Button>(w).Where(b => b.IsVisible).ToArray();
            Assert(buttons.All(b => b.ActualHeight >= 25 && b.ActualWidth > 35), "Размеры кнопок при минимальной ширине");
            var rectangles = buttons.Select(b => b.TransformToAncestor(w).TransformBounds(new Rect(b.RenderSize))).ToArray();
            for (int i = 0; i < rectangles.Length; i++)
                for (int j = i + 1; j < rectangles.Length; j++)
                    if (rectangles[i].IntersectsWith(rectangles[j])) throw new Exception("Пересечение кнопок");
            Write("PASS Кнопки не пересекаются");
            if (mode == "interrupt")
            {
                Write("Проверка аварийного выхода тестового окна");
                Process.GetCurrentProcess().Kill();
                return;
            }

            await w.Bypass.Disconnected();
            await Until(() => Status() == "Ожидание TUN" && !ServiceExists(), "Сигнал остановки TUN снимает обход");
            await w.Bypass.StartStandalone();
            await Until(() => Active() && ServiceExists(), "Возврат TUN восстанавливает обход");

            Click(toggle);
            await Until(() => Status() == "Обход TUN выключен" && !ServiceExists(), "Остановка кнопкой");
            Assert(!JsonDocument.Parse(File.ReadAllText(settings)).RootElement.GetProperty("Enabled").GetBoolean(), "Сохранено выключенное состояние");
            Click(toggle);
            await Until(() => Active() && ServiceExists(), "Повторный запуск кнопкой");
            var enabled = File.ReadAllText(settings);
            Assert(JsonDocument.Parse(enabled).RootElement.GetProperty("Enabled").GetBoolean(), "Сохранено включённое состояние");
            Click(Find<Button>(w).Single(b => b.Content?.ToString() == "Убрать"));
            await Until(() => Status() == "Обход TUN выключен" && !ServiceExists() && !toggle.IsEnabled, "Удаление последнего EXE выключает обход");
            Assert(JsonDocument.Parse(File.ReadAllText(settings)).RootElement.GetProperty("Paths").GetArrayLength() == 0, "Пустой список сохранён");
            Save(w, "empty");
            File.WriteAllText(settings, enabled);
            w.Close();
            await Until(() => closed, "Закрытие пустого окна");
            w = new MullvadLabWindow(settings)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -3000, Top = -3000,
                ShowActivated = false, ShowInTaskbar = false
            };
            closed = false;
            w.Closed += (_, _) => closed = true;
            w.Show();
            await Until(() => Active() && ServiceExists(), "Восстановление из сохранённого списка");
        }
        finally
        {
            if (!closed) w.Close();
            await Until(() => closed && ServiceExists() == occupied, "Закрытие окна и проверка службы");
        }
        Assert(MullvadInterfaces.Detect() == network, "Исходный TUN сохранён");
    }

    [STAThread] static int Main(string[] args)
    {
        if (args is ["--mullvad-worker"]) return MullvadLabSession.Worker().GetAwaiter().GetResult();
        if (args.Length != 1 || args[0] is not ("occupied" or "interrupt" or "window" or "notice" or "notice-motion" or "integration" or "main-window" or "live" or "live-session" or "live-capture" or "live-routes")) return 2;
        folder = Path.Combine(AppContext.BaseDirectory, "evidence", $"{DateTime.Now:yyyyMMdd-HHmmss}-{args[0]}-{Environment.ProcessId}");
        Directory.CreateDirectory(folder);
        Write("Tunnelito.dll SHA256 " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(MullvadLabWindow).Assembly.Location))));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Tunnelito;component/Theme.xaml") });
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                if (args[0] is "notice" or "notice-motion") await TestNotice(args[0] == "notice-motion");
                else if (args[0] == "integration") await Integration();
                else if (args[0] == "main-window") await MainWindowTest();
                else if (args[0].StartsWith("live")) await Live(args[0]);
                else await Test(args[0]);
                Write("DONE " + args[0]);
                app.Shutdown(0);
            }
            catch (Exception ex) { Write("FAIL " + ex); app.Shutdown(1); }
        }));
        return app.Run();
    }
}
