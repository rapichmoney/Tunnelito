using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tunnelito;

internal sealed class MullvadLabWindow : ThemedWindow
{
    internal TunBypass Bypass { get; }
    readonly bool standalone;
    static readonly Brush Green = new SolidColorBrush(Color.FromRgb(127, 211, 166));
    static readonly Brush Subtle = new SolidColorBrush(Color.FromRgb(175, 175, 175));
    readonly List<string> files = [];
    readonly StackPanel rows = new();
    readonly Button toggle = new() { Content = "Включить обход", MinWidth = 145 };
    readonly Button add = new() { Content = "Добавить EXE" };
    readonly Button retry = new() { Content = "Повторить", Margin = new Thickness(0,0,8,0), Visibility = Visibility.Collapsed };
    readonly TextBlock title = Label("Проверяю подключение", 21, true);
    readonly TextBlock subtitle = Label("", 13);
    readonly Grid body = new() { Margin = new Thickness(24,22,24,22) };
    bool closed, busy, pendingClose;

    internal static void ShowFor(Window owner, TunBypass bypass)
    {
        if (Application.Current.Windows.OfType<MullvadLabWindow>().FirstOrDefault(w => w.Bypass == bypass) is { } existing)
        {
            existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        new MullvadLabWindow(bypass) { Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner }.Show();
    }

    static TextBlock Label(string text, double size, bool strong = false) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = strong ? Brushes.White : Subtle,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center
    };

    internal MullvadLabWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TunnelitoLab", "bypass.json")) { }

    internal MullvadLabWindow(string settingsPath)
        : this(new TunBypass(settingsPath, _ => { }, standalone: true), standalone: true) { }

    internal MullvadLabWindow(TunBypass bypass, bool standalone = false)
    {
        Bypass = bypass;
        this.standalone = standalone;
        Title = "Tunnelito · Обход TUN";
        Width = 570; Height = 470; MinWidth = 480; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(13,13,13));
        UseLayoutRounding = true;
        Content = body;
        void Section(FrameworkElement element, bool expand = false)
        {
            Grid.SetRow(element, body.RowDefinitions.Count);
            body.RowDefinitions.Add(new RowDefinition { Height = expand ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            body.Children.Add(element);
        }

        AutomationProperties.SetAutomationId(title, "BypassStatus");
        AutomationProperties.SetAutomationId(subtitle, "BypassDetail");
        Section(title);
        subtitle.Margin = new Thickness(0,5,0,20);
        Section(subtitle);
        var header = new DockPanel { Margin = new Thickness(0,0,0,10) };
        DockPanel.SetDock(add, Dock.Right);
        AutomationProperties.SetAutomationId(add, "AddBypassExe");
        add.Click += Add;
        header.Children.Add(add);
        header.Children.Add(Label("Приложения вне TUN", 16, true));
        Section(header);
        Section(new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, true);
        var hint = Label("Новые подключения выбранных программ и их дочерних процессов идут в обход TUN. Системный DNS остаётся общим. " +
            (standalone ? "Закрытие окна снимает правила." : "При включённой защите от обрыва обход приостановлен."), 13);
        hint.Margin = new Thickness(0,14,0,17);
        Section(hint);

        var actions = new DockPanel { LastChildFill = false };
        AutomationProperties.SetAutomationId(toggle, "ToggleBypass");
        toggle.Click += async (_, _) => await Apply(!Bypass.Enabled);
        DockPanel.SetDock(toggle, Dock.Right);
        actions.Children.Add(toggle);
        retry.Click += async (_, _) => await Apply(true);
        DockPanel.SetDock(retry, Dock.Right);
        actions.Children.Add(retry);
        var open = new Button { Content = standalone ? "Открыть Tunnelito" : "Закрыть" };
        open.Click += (_, _) =>
        {
            try
            {
                if (!standalone) { Close(); return; }
                if (SingleInstance.Activate("")) return;
                var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tunnelito", "Tunnelito.exe");
                if (!File.Exists(exe)) throw new FileNotFoundException("Установленный Tunnelito не найден. Запусти его и включи TUN.");
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { subtitle.Text = ex.Message; }
        };
        actions.Children.Add(open);
        Section(actions);

        Loaded += async (_, _) =>
        {
            Bypass.Changed += Refresh;
            Refresh();
            if (standalone) await Bypass.StartStandalone();
        };
        Closing += CloseSafely;
        Closed += (_, _) => { closed = true; Bypass.Changed -= Refresh; };
    }

    void Refresh()
    {
        if (closed) return;
        files.Clear();
        files.AddRange(Bypass.Paths);
        var state = Bypass.State;
        title.Text = state.Text;
        title.Foreground = state.State == "active" ? Green : Brushes.White;
        subtitle.Text = state.Detail;
        RenderRows(state);
    }

    async void Add(object sender, RoutedEventArgs args)
    {
        var picker = new RunningExePicker(files) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        if (picker.ShowDialog() != true) return;
        try
        {
            foreach (string file in picker.SelectedPaths) _ = MullvadProcessTable.Image(file);
            foreach (string file in picker.SelectedPaths)
                if (!files.Contains(file, StringComparer.OrdinalIgnoreCase)) files.Add(file);
            await Apply(Bypass.Enabled);
        }
        catch (Exception ex) { subtitle.Text = ex.Message; }
    }

    void RenderRows(MullvadLabSession.Status? state = null)
    {
        rows.Children.Clear();
        if (files.Count == 0) rows.Children.Add(Label("Добавь EXE, который должен подключаться в обход TUN.", 14));
        foreach (var file in files)
        {
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,10,0) };
            var filename = Label(Path.GetFileName(file), 14, true);
            filename.TextWrapping = TextWrapping.NoWrap;
            filename.TextTrimming = TextTrimming.CharacterEllipsis;
            filename.ToolTip = file;
            info.Children.Add(filename);
            var activePid = state?.Processes?.GetValueOrDefault(file) ?? 0;
            var text = activePid != 0 ? $"Драйвер подтвердил правило · PID {activePid}" :
                !File.Exists(file) ? "Файл не найден" :
                state?.State == "active" ? "Правило готово к запуску приложения" : Path.GetDirectoryName(file) ?? file;
            var detail = Label(text, 12);
            detail.Margin = new Thickness(0,3,0,0);
            detail.TextWrapping = TextWrapping.NoWrap;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            detail.ToolTip = file;
            if (activePid != 0) detail.Foreground = Green;
            info.Children.Add(detail);
            line.Children.Add(info);
            var remove = new Button { Content = "Убрать", VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(12,7,12,7) };
            AutomationProperties.SetName(remove, "Убрать " + Path.GetFileName(file) + " из обхода TUN");
            remove.Click += async (_, _) => { files.Remove(file); await Apply(Bypass.Enabled); };
            Grid.SetColumn(remove, 1);
            line.Children.Add(remove);
            rows.Children.Add(new Border { Style = (Style)FindResource("Panel"), Padding = new Thickness(14,12,12,12),
                Margin = new Thickness(0,0,5,6), Child = line });
        }
        retry.Visibility = state?.State == "error" && Bypass.Enabled ? Visibility.Visible : Visibility.Collapsed;
        toggle.Content = Bypass.Enabled ? "Остановить обход" : "Включить обход";
        toggle.IsEnabled = files.Count != 0;
    }

    async Task Apply(bool enabled)
    {
        if (busy || closed) return;
        busy = true;
        body.IsEnabled = false;
        try { await Bypass.Save(enabled, files); Refresh(); }
        finally
        {
            busy = false;
            body.IsEnabled = true;
            if (pendingClose) _ = Dispatcher.BeginInvoke(Close);
        }
    }

    async void CloseSafely(object? sender, CancelEventArgs args)
    {
        if (closed) return;
        if (busy) { args.Cancel = true; pendingClose = true; return; }
        if (!standalone) return;
        args.Cancel = true;
        busy = true;
        body.IsEnabled = false;
        await Bypass.Disconnected();
        closed = true;
        _ = Dispatcher.BeginInvoke(Close);
    }
}
