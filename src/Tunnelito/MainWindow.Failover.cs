using System.Windows;
using System.Windows.Controls;

namespace Tunnelito;

public partial class MainWindow
{
    record BackupChoice(string Id, string Label) { public override string ToString() => Label; }
    bool fillingBackup, probingServer;
    readonly ServerHealth health = new();
    System.Diagnostics.Process? observedCore;
    long nextProbe;
    bool httpsVerified;
    // Inspect interface state only. Never send a control request outside the VPN.
    static bool LinkDown(string config)
    {
        try
        {
            var tunnel = KillSwitch.Tunnel(config);
            return !System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback &&
                !string.Equals(n.Name, tunnel, StringComparison.OrdinalIgnoreCase) &&
                n.GetIPProperties().GatewayAddresses.Count > 0);
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { return false; }
    }

    void BackupOpened(object sender, EventArgs e) => RefreshBackupChoices();

    void RefreshBackupChoices()
    {
        var store = backend.ModernStore;
        fillingBackup = true;
        try
        {
            var choices = new List<BackupChoice> { new("", "Только уведомлять") };
            choices.AddRange(store.Profiles.Where(p => IsOrbitServer(p))
                .Select(p => new BackupChoice(p.Id, $"{p.Name} · {p.Core} {p.SubscriptionGroup}".Trim())));
            string id = store.Settings.BackupProfileId;
            if (!choices.Any(x => x.Id == id)) choices.Add(new(id, "Сервер удалён — только уведомлять"));
            BackupServer.ItemsSource = choices;
            BackupServer.SelectedValue = id;
        }
        finally { fillingBackup = false; }
    }

    void BackupChanged(object sender, SelectionChangedEventArgs e)
    {
        if (fillingBackup || !initialized || BackupServer.SelectedItem is not BackupChoice item) return;
        var store = backend.ModernStore;
        var old = store.Settings.BackupProfileId;
        store.Settings.BackupProfileId = item.Id;
        try { store.Save(); }
        catch (Exception ex)
        {
            store.Settings.BackupProfileId = old;
            RefreshBackupChoices();
            ServerNotice("Не удалось сохранить выбор. " + ex.Message);
        }
    }

    System.Diagnostics.Process? noticeCore;
    void ServerNotice(string message, bool restored = false)
    {
        message = ProgramJournal.Clean(message);
        noticeCore = backend.ModernSession.Proxy;
        NormalFooter.Visibility = Visibility.Collapsed;
        var accent = restored ? DesktopNotice.Accent : DesktopNotice.Warning;
        HealthAccent.Background = accent;
        if (trayIcon?.Visible == true && (!IsActive || !IsVisible || quiet || WindowState == WindowState.Minimized))
            NotifyDesktop(restored ? "Связь восстановлена" : "Подключение VPN", message, accent);
        HealthRetry.Visibility = !restored && backend.ModernSession.ProxyRunning ? Visibility.Visible : Visibility.Collapsed;
        HealthMessage.Text = message;
        HealthBanner.Visibility = Visibility.Visible;
    }

    void HideHealth(object sender, RoutedEventArgs e)
    {
        NormalFooter.Visibility = Visibility.Visible;
        HealthBanner.Visibility = Visibility.Collapsed;
    }

    void RetryHealth(object sender, RoutedEventArgs e)
    {
        if (probingServer || backend.ModernBusy) return;
        nextProbe = 0;
        MonitorServer();
    }

    static async Task<bool> ProbeServer(Uri proxy, CancellationToken token)
    {
        foreach (var url in new[]{"https://www.gstatic.com/generate_204", "https://www.microsoft.com/"})
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var response = await Diagnostics.Https(proxy, url, token);
                if (response.Status is >= 200 and < 400) return true;
            }
            catch (Exception) when (!token.IsCancellationRequested) { }
        }
        return false;
    }

    async void MonitorServer()
    {
        var session = backend.ModernSession;
        var store = backend.ModernStore;
        if (leaving || backend.ModernBusy || probingServer) return;
        var core = session.Proxy;
        if (observedCore != core)
        {
            if (core != noticeCore)
            {
                NormalFooter.Visibility = Visibility.Visible;
                HealthBanner.Visibility = Visibility.Collapsed;
            }
            observedCore = core;
            health.Reset();
            httpsVerified = false;
            nextProbe = Environment.TickCount64;
        }
        if (!session.ProxyRunning || session.ActiveProfile is not Profile active ||
            session.ActiveProxy is not Uri proxy || Environment.TickCount64 < nextProbe ||
            store.Settings.RoutingPreset == "direct") return;
        bool Current() => !leaving && !backend.ModernBusy && session.ProxyRunning &&
            session.Proxy == core && session.ActiveProfile?.Id == active.Id;
        probingServer = true;
        HealthRetry.IsEnabled = false;
        try
        {
            bool Down()
            {
                if (!LinkDown(session.ActiveRuntimeConfig)) return false;
                httpsVerified = false;
                if (health.SuspendForNetwork())
                    ServerNotice("Нет подключения к сети. Проверю выбранный сервер, когда сеть вернётся.");
                nextProbe = Environment.TickCount64 + 3000;
                return true;
            }
            if (health.WaitingForNetwork && Down()) return;
            var healthy = await ProbeServer(proxy, lifetime.Token);
            if (!Current() || store.Settings.RoutingPreset == "direct") return;
            if (!healthy && Down()) return;
            httpsVerified = healthy;
            var change = health.Record(healthy);
            nextProbe = Environment.TickCount64 + health.DelaySeconds * 1000L;
            if (change == HealthChange.Restored) ServerNotice("Соединение восстановлено. " + active.Name, true);
            if (change != HealthChange.Lost) return;
            var backup = store.Profiles.FirstOrDefault(p => p.Id == store.Settings.BackupProfileId && p.Id != active.Id);
            var warning = $"Через {active.Name} трижды не удалось открыть сайты.";
            if (backup == null || !backend.CanFailOver)
            {
                ServerNotice(warning + " Сервер не изменён.");
                return;
            }
            ServerNotice(warning + " Пробую " + backup.Name + ".");
            if (!Current() || !backend.CanFailOver || backup.Id != store.Settings.BackupProfileId ||
                !store.Profiles.Contains(backup)) return;
            await session.SwitchProfile(backup);
            if (leaving || session.ActiveProfile?.Id != backup.Id) return;
            backend.ModernSelect(backup);
            var replacement = session.Proxy;
            var ok = session.ActiveProxy is Uri next && await ProbeServer(next, lifetime.Token);
            if (!leaving && session.Proxy == replacement && session.ProxyRunning)
            {
                observedCore = replacement;
                health.Reset();
                httpsVerified = ok;
                if (!ok) health.MarkUnavailable();
                nextProbe = Environment.TickCount64 + (ok ? 60000 : 5000);
                ServerNotice(ok ? $"HTTPS работает через {backup.Name}." : $"Через {backup.Name} сайты пока недоступны.", ok);
            }
        }
        catch (Exception ex)
        {
            if (!leaving) { nextProbe = Environment.TickCount64 + 120000; ServerNotice("Ошибка проверки или смены сервера. " + ex.Message); }
        }
        finally { probingServer = false; HealthRetry.IsEnabled = true; }
    }
}
