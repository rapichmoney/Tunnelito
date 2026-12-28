using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Tunnelito;

public partial class Workspace
{
    AppRelease? appRelease;
    string EffectiveAppRepository => AppUpdates.DefaultRepository;
    void InitializeAppUpdates()
    {
        AppUpdateStatus.Text = "Версия " + AppUpdates.CurrentVersion; AppRepository.Text = EffectiveAppRepository; AppRepository.IsReadOnly = true;
        if (string.IsNullOrWhiteSpace(EffectiveAppRepository)) AppUpdateStatus.Text = "Репозиторий не указан. Проверка обновлений Tunnelito пока отключена.";
    }
    bool checkingRelease;
    long nextReleasePoll, nextMetadataAttempt;
    internal Task PollRelease(CancellationToken token,bool activated=false) =>
        PollReleaseCore(token,activated,AppUpdates.LatestTag,
            ct=>new AppUpdates().Check(EffectiveAppRepository,AppUpdates.CurrentVersion,ct));

    async Task PollReleaseCore(CancellationToken token,bool activated,
        Func<CancellationToken,Task<string?>> latest,Func<CancellationToken,Task<AppRelease>> fetch)
    {
        long now=Environment.TickCount64;
        if (!updateTimer.IsEnabled || closing || !store.Settings.CheckComponentUpdates ||
            checkingRelease || updatesBusy || installingUpdate || askingUpdate ||
            now < nextReleasePoll - (activated ? 45000 : 0)) return;
        checkingRelease=true;
        nextReleasePoll=now+60000;
        var generation=updateCancel;

        bool Current() => !token.IsCancellationRequested && !closing && updateTimer.IsEnabled && store.Settings.CheckComponentUpdates &&
            !updatesBusy && !installingUpdate && !askingUpdate && generation==updateCancel;
        try
        {
            var tag=await latest(token);
            if (!Current() || tag==null || tag==appRelease?.Version ||
                Version.Parse(tag)<=Version.Parse(AppUpdates.CurrentVersion) || now<nextMetadataAttempt) return;
            nextMetadataAttempt=now+120000;
            var release=await fetch(token);
            if (!Current() || !release.Available) return;
            nextMetadataAttempt=0;
            appRelease=release;
            DisplayRelease(release);
            RefreshUpdateButtons();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or
            InvalidDataException or FormatException or System.Text.Json.JsonException or InvalidOperationException)
        {
            nextReleasePoll=now+180000;
        }
        finally { checkingRelease=false; }
    }

    void DisplayRelease(AppRelease appRelease)
    {
        AppUpdateStatus.Text = appRelease.Available ? "Доступна версия " + appRelease.Version : "Установлена актуальная версия " + AppUpdates.CurrentVersion;
        var heading = "Tunnelito " + appRelease.Version;
        AppReleaseTitle.Text = appRelease.Title.Equals(heading, StringComparison.OrdinalIgnoreCase) ? heading : heading + " — " + appRelease.Title;
        AppReleaseSummary.Text = AppUpdates.PlainText(appRelease.Notes, 220);
        AppReleaseNotes.Text = appRelease.Notes.Length > 0 ? appRelease.Notes : "Описание изменений не опубликовано.";
        AppReleaseBanner.Visibility = appRelease.Available ? Visibility.Visible : Visibility.Collapsed;
        AppNotesPanel.Visibility = appRelease.Available ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task<bool> CheckAppUpdates(CancellationToken cancellation)
    {

        if (string.IsNullOrWhiteSpace(EffectiveAppRepository)) { AppUpdateStatus.Text = "Репозиторий не указан. Проверка обновлений Tunnelito пока отключена."; return true; }
        try
        {
            appRelease = await new AppUpdates().Check(EffectiveAppRepository, AppUpdates.CurrentVersion, cancellation);
            DisplayRelease(appRelease);
            return true;
        }
        catch(ReleaseLimit){throw;}
        catch (Exception ex) when (!cancellation.IsCancellationRequested) { appRelease=null; AppReleaseBanner.Visibility=Visibility.Collapsed; AppUpdateStatus.Text = "Не удалось проверить Tunnelito: " + ex.Message; AppNotesPanel.Visibility = Visibility.Collapsed; return false; }
    }
    void SaveAppRepositoryClick(object sender, RoutedEventArgs e) => Safe(async () =>
    {
        if (updatesBusy || installingUpdate) throw new InvalidOperationException("Дождись завершения проверки или установки.");
        store.Settings.AppUpdateRepository = AppUpdates.DefaultRepository;
        store.Save(); await CheckUpdates();
    });
    string? deferredVersion;
    internal void DeferUpdate(string version) => deferredVersion = version;
    bool askingUpdate;
    internal bool CanOfferUpdate => appRelease?.Available == true && deferredVersion != appRelease.Version
        && !askingUpdate && !updatesBusy && !installingUpdate && !closing && !updateCancel.IsCancellationRequested;

    internal void OfferUpdate(Window owner)
    {
        if (!CanOfferUpdate || session.Busy || automationBusy || HasChanges() || !owner.IsEnabled) return;
        AskToInstall(owner);
    }

    void InstallAppClick(object sender, RoutedEventArgs e) => AskToInstall(Window.GetWindow(this));

    void AskToInstall(Window owner)
    {
        if (askingUpdate || closing || updatesBusy || appRelease is not { Available: true } release) return;
        askingUpdate = true;
        try
        {
            deferredVersion = release.Version;
            var prompt = new AppUpdateConsentWindow(release) { Owner = owner };
            if (prompt.ShowDialog() == true && !closing)
                _ = InstallApprovedApp(release, owner);
        }
        finally { askingUpdate = false; }
    }

    async Task InstallApprovedApp(AppRelease release, Window owner)
    {
        if (updatesBusy || installingUpdate || session.Busy || automationBusy || closing || HasChanges())
        {
            var message = HasChanges() ? "Сохрани изменения профиля и снова нажми «Обновить»." : "Дождись завершения текущей операции и снова нажми «Обновить».";
            AppUpdateStatus.Text = message;
            MessageBox.Show(owner, message, "Обновление Tunnelito");
            return;
        }
        updatesBusy = installingUpdate = true; RefreshUpdateButtons(); UpdateStatus();
        Tabs.SelectedIndex = 6;
        foreach (System.Windows.Controls.TabItem tab in Tabs.Items) tab.IsEnabled = tab.Header?.ToString() == "Обновления";
        Navigation.IsEnabled = ProfileList.IsEnabled = false;
        updateCancel.Dispose(); updateCancel = new();
        try
        {
            AppUpdateStatus.Text = "Начинаю загрузку Tunnelito " + release.Version + "…";
            Write(AppUpdateStatus.Text);
            var installer = await new AppUpdates().Download(release, store.Folder, text => AppUpdateStatus.Text = text, updateCancel.Token);
            if (closing) return;
            var helper = Path.Combine(AppContext.BaseDirectory, "Apply-Update.ps1");
            if (!File.Exists(helper)) throw new FileNotFoundException("Не найден помощник установки обновления.");
            var restart=CaptureUpdate();
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", helper, "-ParentId", Environment.ProcessId.ToString(), "-Installer", installer, "-Sha256", release.File.Hash, "-DataFolder", store.Folder }) start.ArgumentList.Add(argument);
            start.ArgumentList.Add("-ResumeToken");start.ArgumentList.Add(restart.Token);
            using var registration = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Tunnelito-Desktop-A7B02E29-4D16-47F0-B8F3-3B829E1F024D_is1");
            var installed = registration?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(installed) && string.Equals(Path.GetFullPath(installed).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            { start.ArgumentList.Add("-InstallDirectory"); start.ArgumentList.Add(installed); }
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить помощник установки.");
            updateClosing=true;
            AppUpdateStatus.Text = "Установщик проверен. Закрываю Tunnelito для обновления.";
            // ClosingWindow waits for updatesBusy before stopping the owned cores.
            updatesBusy = installingUpdate = false;
            Window.GetWindow(this).Close();
        }
        catch (Exception ex)
        {
            var message = ex is OperationCanceledException ? "Загрузка обновления отменена или истекло время ожидания." :
                "Не удалось установить обновление. " + ProgramJournal.Clean(ex.Message);
            Write(message);
            AppUpdateStatus.Text = message;
            if (!closing) MessageBox.Show(owner, message, "Обновление Tunnelito");
        }
        finally
        {
            updatesBusy = installingUpdate = false;
            if (!closing) { foreach (System.Windows.Controls.TabItem tab in Tabs.Items) tab.IsEnabled = true; Navigation.IsEnabled = ProfileList.IsEnabled = true; }
            RefreshUpdateButtons(); UpdateStatus();
        }
    }
}
