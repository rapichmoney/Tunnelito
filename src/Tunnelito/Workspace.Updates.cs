using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Tunnelito;

public partial class Workspace
{
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    CancellationTokenSource updateCancel = new();
    bool updatesBusy, installingUpdate;
    ComponentUpdate? singUpdate, zapretUpdate;
    void InitializeUpdates()
    {
        foreach(var id in new[]{"sing-box","zapret","Xray","mihomo"})
        {
            var exe=id=="zapret" ? store.Settings.ZapretExe : store.Settings.Engines.GetValueOrDefault(id,"");
            if(store.Settings.ComponentInstalls.TryGetValue(id,out var installed) && File.Exists(exe) &&
                string.Equals(installed.Executable,exe,StringComparison.OrdinalIgnoreCase))
                StatusFor(id).Text=ComponentUpdates.RevisionLabel(installed.Revision);
        }
        AutoUpdates.IsChecked = store.Settings.CheckComponentUpdates;
        updateTimer.Tick += (_, _) => { if (store.Settings.CheckComponentUpdates) Safe(CheckUpdates); };
        if (store.Settings.CheckComponentUpdates && Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR") == null) { updateTimer.Start(); Safe(CheckUpdates); }
    }
    bool zapretStaged, singStaged;
    void RefreshUpdateButtons()
    {
        var ready = !updatesBusy && !session.Busy && !automationBusy && !session.ProxyRunning && !session.ZapretRunning;
        InstallSingButton.IsEnabled = ready && singUpdate?.Available == true;
        bool staged = zapretUpdate?.Available == true && zapretStaged;
        InstallZapretButton.IsEnabled = !updatesBusy && !session.Busy && !automationBusy && !closing && zapretUpdate?.Available == true && !staged;
        InstallZapretButton.Content = staged ? "При следующем запуске" : session.ProxyRunning || session.ZapretRunning ? "Подготовить обновление" : "Установить обновление";
        InstallZapretButton.ToolTip = staged ? "Обновление проверено. Перезапусти Tunnelito." :
            session.ProxyRunning || session.ZapretRunning ? "Скачать и проверить без отключения. Применится при следующем запуске." : null;
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(InstallZapretButton,true);
        InstallRequiredButton.IsEnabled = ready;
        InstallAppButton.IsEnabled = InstallAppBannerButton.IsEnabled = !updatesBusy && !session.Busy && !automationBusy && !closing && appRelease?.Available == true;
        CheckUpdatesButton.Visibility = updatesBusy ? Visibility.Collapsed : Visibility.Visible;
        CancelUpdateButton.Visibility = updatesBusy && !installingUpdate ? Visibility.Visible : Visibility.Collapsed;
        InstallSingButton.Visibility = singUpdate?.Available == true && !singStaged && !updatesBusy ? Visibility.Visible : Visibility.Collapsed;
        InstallZapretButton.Visibility = zapretUpdate?.Available == true && !staged && !updatesBusy ? Visibility.Visible : Visibility.Collapsed;
        CheckUpdatesButton.IsEnabled = !updatesBusy;
        AutoUpdates.IsEnabled = !installingUpdate;
    }
    internal event Action<string>? OpenUpdateLog;
    string UpdateIssue(string id,string detail)
    {
        var reason=ProgramJournal.Clean(detail).Replace(" Подробности в журнале.","");
        Write($"Не удалось обновить {id}. {reason}");
        var open=new System.Windows.Controls.Button{Content="Открыть журнал",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
        open.Click+=(_,_)=>OpenUpdateLog?.Invoke(id);
        if(id=="Tunnelito") UpdateIssues.Children.Add(open);
        else
        {
            var status=StatusFor(id);
            var row=(System.Windows.Controls.DockPanel)status.Parent;
            System.Windows.Controls.DockPanel.SetDock(open,System.Windows.Controls.Dock.Right);
            row.Children.Insert(0,open);
            issueButtons.Add((row,open));
        }
        return reason;
    }
    readonly List<(System.Windows.Controls.DockPanel Row,System.Windows.Controls.Button Button)> issueButtons=new();
    async Task CheckUpdates()
    {
        if (updatesBusy || askingUpdate || closing) return;
        updateTimer.Interval=TimeSpan.FromHours(6);
        foreach(var item in issueButtons)item.Row.Children.Remove(item.Button);
        issueButtons.Clear();
        UpdateIssues.Children.Clear();
        updatesBusy = true; RefreshUpdateButtons(); UpdatesStatus.Text = "Проверяю официальные источники…";
        updateCancel.Dispose(); updateCancel = new(); var checker = new ComponentUpdates(store);
        int errors = 0;
        try
        {
            if (!await CheckAppUpdates(updateCancel.Token)) { errors++; UpdateIssue("Tunnelito",AppUpdateStatus.Text); }
            try { singUpdate = await checker.CheckSingBox(updateCancel.Token); SingUpdateStatus.Text = Describe(singUpdate); }
            catch (Exception ex) when (ex is not ReleaseLimit && !updateCancel.IsCancellationRequested) { singUpdate = null; errors++; SingUpdateStatus.Text = UpdateIssue("sing-box","Не удалось проверить. "+ex.Message); }
            try { zapretUpdate = await checker.CheckZapret(updateCancel.Token); ZapretUpdateStatus.Text = Describe(zapretUpdate); }
            catch (Exception ex) when (ex is not ReleaseLimit && !updateCancel.IsCancellationRequested) { zapretUpdate = null; errors++; ZapretUpdateStatus.Text = UpdateIssue("zapret","Не удалось проверить. "+ex.Message); }
            var coreUpdates = new List<ComponentUpdate>();
            if (singUpdate != null) coreUpdates.Add(singUpdate);
            if (zapretUpdate != null) coreUpdates.Add(zapretUpdate);
            var otherStatus = new Dictionary<string,string>();
            foreach(var id in new[]{"Xray","mihomo"})
            {
                try { var update=await checker.CheckProxyCore(id,updateCancel.Token);coreUpdates.Add(update);otherStatus[id]=Describe(update); }
                catch(Exception ex) when(ex is not ReleaseLimit && !updateCancel.IsCancellationRequested) { errors++;otherStatus[id]=UpdateIssue(id,"Не удалось проверить. "+ex.Message); }
            }
            XrayUpdateStatus.Text=otherStatus["Xray"];
            MihomoUpdateStatus.Text=otherStatus["mihomo"];
            foreach(var update in coreUpdates.Where(u=>u.Available))
            {
                if(PendingUpdates.HasCore(store,update))continue;
                try
                {
                    var executable=await checker.PrepareApproved(update,text=>UpdatesStatus.Text=text,updateCancel.Token);
                    if(update.Id=="sing-box")await ValidateNewSingBox(executable,updateCancel.Token);
                    else if(update.Id is "Xray" or "mihomo")await ValidateNewProxyCore(update.Id,executable,updateCancel.Token);
                    else if(update.Id=="zapret")await ValidateNewZapret(executable,updateCancel.Token);
                    updateCancel.Token.ThrowIfCancellationRequested();
                    PendingUpdates.StageCore(store,update,executable);
                    Write(update.Name+" загружен и проверен; будет выбран при следующем запуске.");
                }
                catch(Exception ex) when(ex is not ReleaseLimit && !updateCancel.IsCancellationRequested)
                {
                    errors++;
                    StatusFor(update.Id).Text=UpdateIssue(update.Id,ex.Message);
                }
            }
            var pending=PendingUpdates.Cores(store);
            singStaged=zapretStaged=false;
            foreach(var update in coreUpdates.Where(u=>u.Available && pending.Any(c=>c.Id==u.Id && c.Revision==u.Revision)))
            {
                if(update.Id=="zapret")zapretStaged=true;
                if(update.Id=="sing-box")singStaged=true;
                StatusFor(update.Id).Text=ComponentUpdates.RevisionLabel(update.Revision)+" · применится при следующем запуске";
            }
            var available = coreUpdates.Where(u => u.Available).Select(u => u.Name).ToArray();
            UpdateBanner.Visibility = available.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateNotice.Text = pending.Count>0 ? "Обновления компонентов готовы. Перезапусти Tunnelito." : "Доступны обновления компонентов.";
            UpdatesStatus.Text = errors>0 ? $"Ошибок при проверке и установке — {errors}." :
                pending.Count>0 ? "Перезапусти Tunnelito, чтобы применить обновления компонентов." :
                $"Последняя проверка · {DateTime.Now:dd.MM в HH:mm}";
        }
        catch(ReleaseLimit limit)
        {
            bool auto=store.Settings.CheckComponentUpdates && updateTimer.IsEnabled;
            var time=limit.Until.ToLocalTime().ToString("HH:mm:ss");
            UpdatesStatus.Text=limit.Message+(auto ? $" Повторим в {time}." : $" Попробуй после {time}.");
            if(auto)updateTimer.Interval=limit.Until-DateTimeOffset.UtcNow+TimeSpan.FromSeconds(1);
        }
        catch (OperationCanceledException) { UpdatesStatus.Text = "Проверка обновлений отменена."; }
        finally { updatesBusy = false; RefreshUpdateButtons(); }
    }
    System.Windows.Controls.TextBlock StatusFor(string id)=>id switch
    {
        "zapret"=>ZapretUpdateStatus, "sing-box"=>SingUpdateStatus, "Xray"=>XrayUpdateStatus,
        "mihomo"=>MihomoUpdateStatus, _=>throw new ArgumentOutOfRangeException(nameof(id))
    };
    static string Describe(ComponentUpdate update) =>
        update.Available ? update.Current+" → "+ComponentUpdates.RevisionLabel(update.Revision) :
        update.Current+" · "+update.Status;
    void GuardUpdate()
    {
        if (closing || updatesBusy || session.Busy || automationBusy || session.ProxyRunning || session.ZapretRunning) throw new InvalidOperationException("Сначала останови VPN и zapret и дождись завершения операций.");
    }
    async Task Install(ComponentUpdate? update)
    {
        if (update?.Id=="zapret" && update.Available && (session.ProxyRunning || session.ZapretRunning))
        {
            await CheckUpdates();
            return;
        }
        GuardUpdate();
        if (update == null || !update.Available) throw new InvalidOperationException("Сначала проверь обновления.");
        var version = ComponentUpdates.RevisionLabel(update.Revision);
        updatesBusy = installingUpdate = true; RefreshUpdateButtons(); updateCancel.Dispose(); updateCancel = new();
        Tabs.SelectedIndex = 6;
        foreach (System.Windows.Controls.TabItem tab in Tabs.Items) tab.IsEnabled = tab.Header?.ToString() == "Обновления";
        ProfileList.IsEnabled = false; UpdateStatus();
        var old = update.Id == "sing-box" ? store.Settings.Engines.GetValueOrDefault("sing-box", "") : store.Settings.ZapretExe;
        var receipt = store.Settings.ComponentInstalls.GetValueOrDefault(update.Id);
        var oldArgs = store.Settings.ZapretArgs; var oldStrategies = store.Settings.StrategyList;
        bool activated = false;
        try
        {
            var executable = await new ComponentUpdates(store).PrepareApproved(update, text => UpdatesStatus.Text = text, updateCancel.Token);
            if (session.Busy || automationBusy || session.ProxyRunning || session.ZapretRunning) throw new InvalidOperationException("Во время загрузки запущен компонент. Обновление не применено; останови его и повтори.");
            if (update.Id == "sing-box") await ValidateNewSingBox(executable, updateCancel.Token);
            updateCancel.Token.ThrowIfCancellationRequested();
            if (update.Id == "sing-box") store.Settings.Engines["sing-box"] = executable;
            else { await ValidateNewZapret(executable,updateCancel.Token); Flowseal2.Bind(store.Settings, executable); }
            store.Settings.ComponentInstalls[update.Id] = new(update.Revision, executable, old, DateTimeOffset.UtcNow,
                update.Id=="zapret" ? oldArgs : null, update.Id=="zapret" ? oldStrategies : null);
            try { store.Save(); activated = true; }
            catch { if (update.Id == "sing-box") store.Settings.Engines["sing-box"] = old; else store.Settings.ZapretExe = old; store.Settings.ZapretArgs = oldArgs; store.Settings.StrategyList = oldStrategies; if (receipt == null) store.Settings.ComponentInstalls.Remove(update.Id); else store.Settings.ComponentInstalls[update.Id] = receipt; throw; }
            if (update.Id == "sing-box") SingExe.Text = executable; else ZapretExe.Text = executable;
            if (update.Id == "zapret") { ZapretArgs.Text = store.Settings.ZapretArgs; StrategyList.Text = store.Settings.StrategyList; }
            UpdatesStatus.Text = update.Name + " обновлён. Запуск — отдельной кнопкой."; Write(UpdatesStatus.Text);
        }
        catch (Exception ex) { UpdatesStatus.Text = ex is OperationCanceledException ? "Обновление отменено. Прежний компонент сохранён." : "Обновление не применено: " + ex.Message; throw; }
        finally { updatesBusy = installingUpdate = false; foreach (System.Windows.Controls.TabItem tab in Tabs.Items) tab.IsEnabled = true; ProfileList.IsEnabled = true; RefreshSetup(); UpdateStatus(); }
        if (activated) await CheckUpdates();
    }
    async Task ValidateNewSingBox(string executable, CancellationToken cancellation)
    {
        UpdatesStatus.Text = "Проверяю сохранённые конфигурации новым sing-box…";
        var scratch = new Store(Path.Combine(store.Folder, "components", "validation-" + Guid.NewGuid().ToString("N")));
        scratch.Settings.Engines["sing-box"] = executable;
        var validator = new EngineSession(scratch, Write);
        foreach (var profile in store.Profiles.Where(p => p.Core == "sing-box"))
        {
            cancellation.ThrowIfCancellationRequested();
            await validator.Check(new Profile{Core=profile.Core,Config=RuntimePolicy.Config(profile,store.Settings,ConnectionMode.VpnOnly)});
            bool supportsCombined = profile.Managed || (JsonTools.Object(profile.Config)["inbounds"] as System.Text.Json.Nodes.JsonArray)?.Any(n => JsonTools.Text(n?["type"]) == "tun" && JsonTools.Text(n?["auto_route"]) == "true") == true;
            if (supportsCombined && store.Settings.ConditionalRouting)
            {
                var combined = RuntimePolicy.Config(profile, store.Settings, ConnectionMode.Combined);
                await validator.Check(new Profile { Config = combined });
            }
        }
    }
    async Task ValidateNewProxyCore(string id,string executable,CancellationToken cancellation)
    {
        var scratch=new Store(Path.Combine(store.Folder,"components","validation-"+Guid.NewGuid().ToString("N")));
        scratch.Settings.Engines[id]=executable;
        foreach(var profile in store.Profiles.Where(p=>p.Core==id))
        {
            cancellation.ThrowIfCancellationRequested();
            bool legacyVless=false;
            var validator=new EngineSession(scratch,line=>{
                if(line.Contains("settings.vnext",StringComparison.OrdinalIgnoreCase) && line.Contains("removed",StringComparison.OrdinalIgnoreCase))
                    legacyVless=true;
                Write(line);
            });
            try
            {
                await validator.Check(new Profile{Core=profile.Core,Config=RuntimePolicy.Config(profile,store.Settings,ConnectionMode.VpnOnly)});
            }
            catch(Exception ex) when(!cancellation.IsCancellationRequested)
            {
                var cause=legacyVless ? "Новая версия Xray не принимает старый формат VLESS (settings.vnext)." : ex.Message;
                throw new InvalidOperationException($"Профиль «{profile.Name}». {cause} Обновление не установлено. Проверь профиль в разделе «Подписки и профили».",ex);
            }
        }
    }
    async Task ValidateNewZapret(string executable,CancellationToken cancellation)
    {
        var settings=System.Text.Json.JsonSerializer.Deserialize<Preferences>(System.Text.Json.JsonSerializer.Serialize(store.Settings))!;
        Flowseal2.Bind(settings,executable);
        foreach(var mode in new[]{ConnectionMode.ZapretOnly,ConnectionMode.Combined})
        {
            var start=new ProcessStartInfo(executable){WorkingDirectory=System.IO.Path.GetDirectoryName(executable)!,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add("--dry-run");
            foreach(var arg in Flowseal2.Compile(executable,RuntimePolicy.ZapretArguments(settings,mode)))start.ArgumentList.Add(arg);
            using var process=Process.Start(start)??throw new InvalidOperationException("Не удалось проверить новый zapret.");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(timeout.Token);if(process.ExitCode!=0)throw new InvalidOperationException("Новый zapret отклонил параметры: "+ProgramJournal.Clean(await output+await error)); }
            finally { if(!process.HasExited)process.Kill(true); }
        }
    }
    void AutoUpdatesChanged(object sender, RoutedEventArgs e) => Safe(() =>
    {
        store.Settings.CheckComponentUpdates = AutoUpdates.IsChecked == true; store.Save();
        if (store.Settings.CheckComponentUpdates) { updateTimer.Start(); Safe(CheckUpdates); } else { updateTimer.Stop(); if (!installingUpdate) updateCancel.Cancel(); PendingUpdates.Cancel(store);
            if(singStaged && singUpdate!=null)SingUpdateStatus.Text=Describe(singUpdate);
            if(zapretStaged && zapretUpdate!=null)ZapretUpdateStatus.Text=Describe(zapretUpdate);
            singStaged=zapretStaged=false;
            UpdatesStatus.Text="Автоматическая проверка выключена.";
            RefreshUpdateButtons();
        }
        return Task.CompletedTask;
    });
    void OpenUpdatesClick(object sender, RoutedEventArgs e) => Tabs.SelectedIndex = 6;
    void CheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (updatesBusy) return;
        deferredVersion = null;
        Safe(CheckUpdates);
    }
    void InstallSingClick(object sender, RoutedEventArgs e) => Safe(() => Install(singUpdate));
    void InstallZapretClick(object sender, RoutedEventArgs e) => Safe(() => Install(zapretUpdate));
    void CancelUpdatesClick(object sender, RoutedEventArgs e) => updateCancel.Cancel();
    void ReleasePage(ComponentUpdate? update)
    {
        if (update == null) throw new InvalidOperationException("Сначала проверь обновления.");
        if (!update.Page.StartsWith("https://github.com/", StringComparison.Ordinal)) throw new InvalidDataException("Некорректная страница источника.");
        Process.Start(new ProcessStartInfo(update.Page) { UseShellExecute = true });
    }
    void SingReleaseClick(object sender, RoutedEventArgs e) => Safe(() => { ReleasePage(singUpdate); return Task.CompletedTask; });
    void ZapretReleaseClick(object sender, RoutedEventArgs e) => Safe(() => { ReleasePage(zapretUpdate); return Task.CompletedTask; });
    void Rollback(string id)
    {
        GuardUpdate(); var record = store.Settings.ComponentInstalls.GetValueOrDefault(id) ?? throw new InvalidOperationException("Предыдущая установка не сохранена.");
        if (!File.Exists(record.PreviousExecutable)) throw new InvalidOperationException("Прежний EXE недоступен. Укажи путь на вкладке «Ядра».");
        if (MessageBox.Show(Window.GetWindow(this), "Вернуть прежний путь к " + id + "?\n" + record.PreviousExecutable, "Откат компонента", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (id == "sing-box") { store.Settings.Engines[id] = record.PreviousExecutable; SingExe.Text = record.PreviousExecutable; } else { if(record.PreviousArgs!=null) {
            store.Settings.ZapretExe=record.PreviousExecutable;
            store.Settings.ZapretArgs=record.PreviousArgs;
            store.Settings.StrategyList=record.PreviousStrategies??"";
        } else Flowseal2.Bind(store.Settings, record.PreviousExecutable);
        ZapretExe.Text=store.Settings.ZapretExe; ZapretArgs.Text=store.Settings.ZapretArgs; StrategyList.Text=store.Settings.StrategyList; }
        store.Settings.ComponentInstalls.Remove(id); store.Save(); UpdatesStatus.Text = "Прежний компонент выбран. Запуск — вручную.";
    }
    void RollbackSingClick(object sender, RoutedEventArgs e) => Safe(() => { Rollback("sing-box"); return Task.CompletedTask; });
    void RollbackZapretClick(object sender, RoutedEventArgs e) => Safe(() => { Rollback("zapret"); return Task.CompletedTask; });
}
