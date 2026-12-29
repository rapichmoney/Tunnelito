using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Tunnelito;
public sealed class ModernServer
{
    public string Name {get;set;}="";
    public string ProfileId {get;set;}="";
}
public sealed class ModernUiState
{
    public bool Motion,Glass,CityMotion,QuietMode,TrayEnabled,AutoServer,AutoStrategy;
    public string Server="";
    public List<ModernServer> Servers=[];
    public List<RouteRule> Rules=[];
}
public partial class MainWindow : Window
{
    readonly bool hadBrandSettings=File.Exists(Path.Combine(BrandIdentity.DataFolder,"settings.json"));
    readonly Workspace backend;
    readonly ModernUiState state=new();
    readonly DispatcherTimer refresh=new(){Interval=TimeSpan.FromMilliseconds(500)};
    readonly HashSet<string> pendingRules=[];
    readonly Dictionary<string,string> latencyResults=[];
    readonly Dictionary<string,long?> latencyMilliseconds=[];
    readonly CancellationTokenSource lifetime=new();
    bool initialized,loadingUi,refreshingRoutes,leaving,vpn,zapret,vpnBusy,zapretBusy;
    int currentPage,lastProcessId;
    string profileFingerprint="",ruleFingerprint="",selectedId="",lastMessage="";
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr h,int a,ref int v,int size);
    public MainWindow()
    {
        App.UseOrbitUi=!legacyUi;InitializeComponent();if(legacyUi)LoadClassicLayout();
        var root = (UIElement)Content;
        Content = null;
        Content = new System.Windows.Documents.AdornerDecorator { Child = root };
        Title=BuildEdition.DisplayName+" "+AppUpdates.CurrentVersion;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && ChangesOverlay.IsVisible && ChangesOverlay.IsHitTestVisible && !quiet)
            {
                e.Handled = true;
                CloseChanges();
            }
        };
        BuildVersion.Text = ChangesVersion.Text = AppUpdates.CurrentVersion;
        System.Windows.Automation.AutomationProperties.SetName(VersionButton,"О программе Tunnelito "+BuildVersion.Text);
        InitializeTransitions();
        Width=Math.Min(legacyUi?1320:1380,SystemParameters.WorkArea.Width-32);Height=Math.Min(legacyUi?920:900,SystemParameters.WorkArea.Height-32);
        MinWidth=Math.Min(legacyUi?1040:1000,Width);MinHeight=Math.Min(legacyUi?740:680,Height);
        backend=new Workspace();backend.OpenUpdateLog+=OpenJournal;backend.RuleListImportRequested+=OpenDomainBatch;backend.ModernPrepareData();BackendHost.Content=backend;
        backend.ModernSession.Changed+=()=>Dispatcher.BeginInvoke(RefreshFromBackend);
        backend.ModernSession.UnexpectedVpnExit += () => Dispatcher.BeginInvoke(() =>
        {
            if (leaving || backend.ModernSession.ProxyRunning) return;
            ServerNotice(backend.ModernKillSwitchBlocked
                ? "Ядро VPN остановилось. Интернет заблокирован. Подключись снова или выключи VPN, чтобы снять блокировку."
                : "Ядро VPN остановилось. Подключись снова.");
        });
        backend.ConnectionSnapshotsChanged+=()=>Dispatcher.BeginInvoke(()=>{RefreshProfiles();if(!legacyUi)RefreshOrbitTree();});
        backend.RoutesAutomaticallyApplied+=(applied,message)=>{if(applied&&backend.ModernSession.ActiveProfile is {} active)pendingRules.Remove(active.Id);Toast(message);RefreshRoutes();};
        backend.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Tunnelito;component/Theme.xaml")});
        foreach(var pair in new[]{("Page","#101318"),("Surface","#1B1E25"),("Ink","#ECEEF2"),("Muted","#9DA3AF"),("Line","#3D4350"),("Accent","#D2DAE6"),("Selected","#303641"),("Action","#444C59")})backend.Resources[pair.Item1]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair.Item2));
        if(backend.ThemeChoice.Parent is FrameworkElement themePanel)themePanel.Visibility=Visibility.Collapsed;
        backend.ModernEmbed();
        if(!legacyUi)
        {
            backend.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Tunnelito;component/OrbitTheme.xaml")});
            foreach(var pair in new[]{("Page","#0C0C0C"),("Surface","#171717"),("Ink","#EEEEEE"),("Muted","#929292"),("Line","#353535"),("Accent","#DDDDDD"),("Selected","#303030"),("Action","#444444")})backend.Resources[pair.Item1]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair.Item2));
        }
        backend.ModernSectionChanged+=SyncModernSection;

        AdvancedSection.ItemsSource=BuildEdition.Developer ? new[]{"Профиль: подключение и TUN","JSON / YAML","Ядра","Маршруты и диагностика","Импорт из приложений","Обновления","Профили и подписки"} : new[]{"Подключение и DNS","Обновления"};
        var p=backend.ModernStore.Settings;ProfileSortChoice.SelectedIndex=p.ServerLatencyDescending?1:0;
        state.Motion=p.InterfaceMotion;state.Glass=p.GraphiteGlass;state.CityMotion=p.AsciiBackground;state.QuietMode=p.QuietMode;state.TrayEnabled=p.TrayEnabled;
        state.AutoServer=p.AutoServer;state.AutoStrategy=p.AutoZapret;
        AutoServer.IsChecked=p.AutoServer;AutoStrategy.IsChecked=p.AutoZapret;MotionChoice.IsChecked=state.Motion;GlassChoice.IsChecked=state.Glass;CityMotionChoice.IsChecked=state.CityMotion;
        ScopeChoice.ItemsSource=new[]{"Discord и правила zapret","Все подходящие подключения"};ScopeChoice.SelectedIndex=p.ZapretDiscordOnly?0:1;
        RulesFilter.ItemsSource=new[]{"Все правила","Приложения","Домены","IP / подсети"};RulesFilter.SelectedIndex=0;
        SizeChanged+=(_,_)=>WindowClip.Rect=new Rect(0,0,ActualWidth,ActualHeight);
        InitializeQuietMode();App.Motion=state.Motion;
        InitializeOverlay();
        InitializeWindowDrops();
        InitializeWindowClipboard();
        InitializeRuleTools();
        InitializeHttpsSettings();
        InitializeOrbit();
        InitializeKillSwitch();
        initialized=true;RefreshFromBackend();SelectPage(0);
        InitializeConnectionFilters();
        LoadZapretStrategies();
        LoadSharedConnection();
        RefreshBackupChoices();
        void VisibilityChanged()
        {
            if (!initialized || leaving) return;
            UpdateCityMotion();
            if (IsVisible && WindowState != WindowState.Minimized) RefreshFromBackend();
        }
        StateChanged += (_,_) => VisibilityChanged();
        IsVisibleChanged += (_,_) => VisibilityChanged();
        if (Environment.GetCommandLineArgs().Contains("--preview-update-notice", StringComparer.Ordinal))
            Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() => NotifyUpdate("1.2.0 (предпросмотр)")));
        Loaded += async (_, _) => await StartTelegramProxyOnLoad();
        Activated+=(_,_)=>{if(!leaving) _=backend.PollRelease(lifetime.Token,activated:true);};
        refresh.Tick+=(_,_)=>{
            if(!leaving) _=backend.PollRelease(lifetime.Token);
            if (backend.CanOfferUpdate && !leaving && notifiedVersion != backend.ModernUpdateVersion &&
                !quiet && !ChangesOverlay.IsVisible &&
                ((IsVisible && WindowState != WindowState.Minimized) || trayIcon?.Visible == true))
            {
                notifiedVersion = backend.ModernUpdateVersion;
                NotifyUpdate(notifiedVersion);
            }
            if (IsVisible && WindowState != WindowState.Minimized) RefreshFromBackend();
            else
            {
                vpn = backend.ModernSession.ProxyRunning;
                zapret = backend.ModernSession.ZapretRunning;
                RefreshTrayStatus();
            }
            MonitorServer();
        };
        Closed+=(_,_)=>{StopDrawerFrames();leaving=true;desktopNotice?.Close();refresh.Stop();lifetime.Cancel();};
    }
    void Ready(object sender,RoutedEventArgs e)
    {
        ApplyGlass();UpdateCityMotion();BrandTitle.AnimationEnabled=App.Motion;BrandTitle.Present(BrandIdentity.ClaimIntroduction(backend.ModernStore,hadBrandSettings));InitializeTray();refresh.Start();FadeIn(Shell,0,180);
    }
    string? notifiedVersion;
    void RefreshFromBackend()
    {
        if(leaving)return;
        var store=backend.ModernStore;var session=backend.ModernSession;
        vpn=session.ProxyRunning;zapret=session.ZapretRunning;vpnBusy=zapretBusy=backend.ModernBusy;
        BrandTitle.ConnectionState(session.Busy,(session.ProxyRunning ? !(health.Unavailable && observedCore == session.Proxy) : session.ZapretRunning) && !session.Busy);
        UpdatePowerControl(VpnPower,VpnAction,VpnGlyph,vpn,vpnBusy,"VPN");UpdatePowerControl(ZapretPower,ZapretAction,ZapretGlyph,zapret,zapretBusy,"zapret");
        ChangeLabel(VpnStatus,vpnBusy?"Выполняется операция…":vpn?store.Settings.RoutingPreset=="direct"?"Трафик напрямую · "+session.ActiveProfile?.Core:"Ядро "+session.ActiveProfile?.Core+" запущено":"Выключен");
        ChangeLabel(ZapretStatus,zapretBusy?"Выполняется операция…":zapret?"winws запущен":"Выключен");
        RefreshPresetButtons();
        HttpsStatus.Text="HTTPS: "+backend.ModernHttps;Latency.Text=backend.ModernTcp;
        Strategy.Text=string.IsNullOrWhiteSpace(store.Settings.ZapretArgs)?"Стратегия не выбрана":store.Settings.AutoZapret?"Автоподбор включён":"Стратегия из настроек";
        var fingerprint=string.Join('|',store.Profiles.Select(p=>p.Id+":"+p.Name+":"+p.SubscriptionGroup));
        bool profilesChanged=fingerprint!=profileFingerprint;
        if(profilesChanged)
        {
            profileFingerprint=fingerprint;state.Servers=store.Profiles.Where(p=>legacyUi?p.Core!="zapret":IsOrbitServer(p)).Select(p=>new ModernServer{ProfileId=p.Id,Name=p.Name+(store.Profiles.Count(s=>s.Name==p.Name)>1?" ["+p.Id[..6]+"]":"")}).ToList();
            loadingUi=true;ServerChoice.ItemsSource=new[]{"Автоматически"}.Concat(state.Servers.Select(s=>s.Name)).ToArray();RefreshGroups();loadingUi=false;RefreshProfiles();
        }
        var selected=backend.ModernProfile;string id=selected?.Id??"";
        string rules=RulesFingerprint();
        if(!rulesDialogOpen&&rules!=ruleFingerprint){selectedId=id;LoadProfileRules();}
        loadingUi=true;
        state.AutoServer=store.Settings.AutoServer;state.AutoStrategy=store.Settings.AutoZapret;
        AutoServer.IsChecked=state.AutoServer;AutoStrategy.IsChecked=state.AutoStrategy;
        state.Server=state.AutoServer?"Автоматически":state.Servers.FirstOrDefault(s=>s.ProfileId==id)?.Name??"";
        if(ServerChoice.SelectedItem?.ToString()!=state.Server)ServerChoice.SelectedItem=state.Server;
        loadingUi=false;
        var displayProfile=vpn?session.ActiveProfile:selected;
        string transport=vpn?session.ActiveTransport:displayProfile!=null?ConnectionTransport.Planned(displayProfile,store.Settings,RuntimePolicy.Mode(true,zapret)):"";
        string traffic=transport.Length>0?" · "+(vpn?"":"При подключении: ")+transport:"";
        ServerHint.Text=(vpn?"Работает: "+session.ActiveProfile?.Name:state.AutoServer?"Автовыбор при подключении":selected?.Core??"Импортируй профиль")+traffic;
        int pid=session.ProxyRunning?session.Proxy!.Id:0;if(pid!=lastProcessId){lastProcessId=pid;if(session.ActiveProfile!=null)pendingRules.Remove(session.ActiveProfile.Id);}
        if(backend.ModernMessage.Length>0&&backend.ModernMessage!=lastMessage){lastMessage=backend.ModernMessage;Toast(ProgramJournal.Clean(lastMessage));}

        if(JournalPanel.Visibility==Visibility.Visible)RefreshJournal();
        if(currentPage==4)RefreshConnections();
        UpdateConnectionClocks();RefreshTrayStatus();RefreshOrbit();RefreshHttpsStatus();
    }
    void LoadProfileRules()
    {
        var profile=backend.ModernProfile;state.Rules.Clear();deletedRule=null;UndoRuleButton.Visibility=Visibility.Collapsed;
        if(profile!=null)
        {
            int index=0;
            foreach(var q in SharedRouting.Rules(profile,backend.ModernStore.Settings))
            {
                string id=q.Id.Length>0?q.Id:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(q.Kind+"|"+q.Value+"|"+index++)))[..24];
                state.Rules.Add(new(){Id=id,Kind=q.Kind,Value=q.Value,Name=q.Name.Length>0?q.Name:q.Kind=="process_path"?Path.GetFileName(q.Value):q.Value,Route=q.Zapret?"Через zapret":q.Direct?"Напрямую":"Через VPN",OutboundTag=q.Outbound});
            }
            ruleFingerprint=RulesFingerprint();
        }
        else ruleFingerprint="";
        state.Rules.Add(new(){Id="source-default",Kind="default",Name="Остальные подключения",Route=RoutingFallback.Label(backend.ModernStore.Settings.FallbackRoute)});RefreshRoutes();
    }
    string RulesFingerprint()=>backend.ModernProfile is Profile p?p.Id+"|"+backend.ModernStore.Settings.FallbackRoute+"|"+System.Text.Json.JsonSerializer.Serialize(SharedRouting.Rules(p,backend.ModernStore.Settings)):"";
    bool PersistRules()
    {
        try
        {
            var profile=backend.ModernProfile??throw new InvalidOperationException("Выбери профиль.");
            string proxy=ProxyTag(profile);
            var routes=state.Rules.Where(r=>r.Kind!="default").Select(r=>new QuickRoute(r.Kind,r.Value,r.Route=="Через zapret"?"@zapret":r.Route=="Напрямую"?"@direct":r.OutboundTag.Length>0&&!r.OutboundTag.StartsWith('@')?r.OutboundTag:proxy,r.Route=="Напрямую",r.Route=="Через zapret",r.Name,r.Id)).ToArray();
            backend.ModernSaveRoutes(routes);ruleFingerprint=RulesFingerprint();foreach(var p in backend.ModernStore.Profiles)pendingRules.Add(p.Id);RefreshRoutes();return true;
        }
        catch(Exception ex){LoadProfileRules();Toast(ProgramJournal.Clean(ex.Message));return false;}
    }
    static string ProxyTag(Profile profile)
    {
        if(profile.Core is not ("sing-box" or "Xray"))return "proxy";
        var root=JsonTools.Object(profile.Config);var outbounds=root["outbounds"] as System.Text.Json.Nodes.JsonArray??[];
        return outbounds.FirstOrDefault(o=>JsonTools.Text(o?[profile.Core=="Xray"?"protocol":"type"]) is not ("direct" or "freedom" or "block" or "blackhole" or "dns")&&JsonTools.Text(o?["tag"]).Length>0)?["tag"]?.ToString()??"proxy";
    }
    void Navigate(object sender,RoutedEventArgs e){if(sender is Button b&&int.TryParse(b.Tag?.ToString(),out int i))NavigateWithMotion(i);}
    void SelectPage(int index)
    {
        CancelPageExit();
        if(!legacyUi)
        {
            if(index==3){ShowOrbitSettings(true);return;}
            ShowOrbitSettings(false);OrbitConnectionPage.Visibility=Visibility.Collapsed;
            OrbitHome.Visibility=index==0?Visibility.Visible:Visibility.Collapsed;OrbitContentArea.Visibility=index==0?Visibility.Collapsed:Visibility.Visible;
        }
        if(index==3)LoadSharedConnection();
        AdvancedHost.Visibility=Visibility.Collapsed;Scroller.Visibility=Visibility.Visible;
        settingsDetail=false;
        AdvancedBack.Content="Вернуться к панели";
        AdvancedTitle.Text="Параметры профиля и программы";
        ConnectionBack.Content="Вернуться к планете";
        currentPage=index;var pages=new[]{HomePage,ProfilesPage,AppsPage,SettingsPage,ConnectionsPage};for(int i=0;i<pages.Length;i++)pages[i].Visibility=i==index?Visibility.Visible:Visibility.Collapsed;
        foreach(var b in Navigation.Children.OfType<Button>()){bool active=b.Tag?.ToString()==index.ToString();b.Background=new SolidColorBrush(active?Color.FromArgb(22,230,235,245):Colors.Transparent);b.BorderBrush=new SolidColorBrush(active?Color.FromArgb(35,230,235,245):Colors.Transparent);}
        backend.ModernConnectionsVisible=index==4;Scroller.ScrollToTop();if(index==1)RefreshProfiles();if(index==4)RenderConnections(entering:true);UpdateOrbitPlayback();
    }
    void ServerChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!initialized||loadingUi)return;
        try
        {
            string value=ServerChoice.SelectedItem?.ToString()??"";
            if(value=="Автоматически")backend.ModernAuto(true,backend.ModernStore.Settings.AutoZapret);
            else{var item=state.Servers.FirstOrDefault(s=>s.Name==value);if(item!=null){backend.ModernAuto(false,backend.ModernStore.Settings.AutoZapret);backend.ModernSelect(backend.ModernStore.Profiles.Single(p=>p.Id==item.ProfileId));}}
            RefreshFromBackend();RefreshProfiles();
        }
        catch(Exception ex){Toast(ex.Message);}
    }
    void ScopeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!initialized||loadingUi)return;try{backend.ModernScope(ScopeChoice.SelectedIndex==0);}catch(Exception ex){loadingUi=true;ScopeChoice.SelectedIndex=backend.ModernStore.Settings.ZapretDiscordOnly?0:1;loadingUi=false;Toast(ex.Message);}
    }
    void ToggleVpn(object sender,RoutedEventArgs e){if(!backend.ModernBusy)backend.ModernToggleVpn();}
    void ToggleZapret(object sender,RoutedEventArgs e){if(!backend.ModernBusy&&!RestartForAdmin())backend.ModernToggleZapret();}

    bool RestartForAdmin()
    {
        if (EngineSession.IsAdmin()) return false;
        if (backend.ModernBusy) return true;
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            if (Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR") is { Length: >0 } folder)
            {
                start.ArgumentList.Add("--test-data-dir");
                start.ArgumentList.Add(folder);
            }
            start.ArgumentList.Add("--wait-for-instance");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            using var elevated = System.Diagnostics.Process.Start(start);
            if (elevated != null) Close();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { Toast("Запрос прав администратора отменён."); }
        catch (System.ComponentModel.Win32Exception ex) { Toast(ProgramJournal.Clean(ex.Message)); }
        return true;
    }
    void CheckTcp(object sender,RoutedEventArgs e)=>backend.ModernTcpCheck();
    void CheckHttps(object sender,RoutedEventArgs e)=>backend.ModernHttpsCheck();
    void RefreshGroups()
    {
        string current=GroupChoice.SelectedItem?.ToString()??"Все группы";GroupChoice.ItemsSource=new[]{"Все группы","Без группы"}.Concat(backend.ModernStore.Settings.SubscriptionGroups.Concat(backend.ModernStore.Profiles.Select(p=>p.SubscriptionGroup)).Where(s=>s.Length>0).Distinct().Order()).ToArray();GroupChoice.SelectedItem=GroupChoice.Items.Contains(current)?current:"Все группы";
    }
    void GroupChanged(object sender,SelectionChangedEventArgs e){if(initialized&&!loadingUi)RefreshProfiles();}
    void ProfileSortChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!initialized||loadingUi)return;backend.ModernStore.Settings.ServerLatencyDescending=ProfileSortChoice.SelectedIndex==1;backend.ModernStore.Save();RefreshProfiles();if(!legacyUi)RefreshOrbitTree();
    }
    void RefreshProfiles()
    {
        if(ProfileRows==null)return;LoadConnectionSnapshots();ProfileRows.Children.Clear();string group=GroupChoice.SelectedItem?.ToString()??"Все группы";
        foreach(var profile in ServerLatencyOrder.Sort(backend.ModernStore.Profiles.Where(p=>legacyUi||IsOrbitServer(p)).Where(p=>group=="Все группы"||group=="Без группы"&&p.SubscriptionGroup.Length==0||p.SubscriptionGroup==group).Where(p=>ProfileCoreFilter.SelectedIndex==0||p.Core==ProfileCoreFilter.SelectedValue?.ToString()),latencyMilliseconds,backend.ModernStore.Settings.ServerLatencyDescending))
        {
            var row=new Grid{Margin=new Thickness(0,0,0,12)};row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});row.ColumnDefinitions.Add(new(){Width=new GridLength(110)});if(BuildEdition.Developer)row.ColumnDefinitions.Add(new(){Width=new GridLength(130)});row.ColumnDefinitions.Add(new(){Width=new GridLength(110)});
            var text=new StackPanel{Margin=new Thickness(0,0,12,0),ToolTip=ConnectionSnapshots.Get(backend.ModernStore,profile)?.Details};text.MouseLeftButtonUp+=(_,_)=>{var report=ConnectionSnapshots.Get(backend.ModernStore,profile);if(report!=null)MessageBox.Show(this,report.Details,"Проверка подключения",MessageBoxButton.OK,MessageBoxImage.Information);};text.Children.Add(new TextBlock{Text=profile.Name,FontSize=16,TextTrimming=TextTrimming.CharacterEllipsis});text.Children.Add(new TextBlock{Text=profile.Core+" · "+(profile.SubscriptionGroup.Length>0?profile.SubscriptionGroup:"Без группы")+" · "+latencyResults.GetValueOrDefault(profile.Id,"HTTPS не проверен"),TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(0,5,0,0)});row.Children.Add(text);
            var change=new Button{Content="Настроить",Margin=new Thickness(0,0,10,0)};change.Click+=(_,_)=>{if(backend.ModernSelect(profile))ShowAdvanced(1);};Grid.SetColumn(change,2);if(BuildEdition.Developer)row.Children.Add(change);

            if (profile.Core!="zapret")
            {
                bool active=probingProfileId==profile.Id;
                var ping=new Button
                {
                    Content=active?"Отменить":"Пинг",
                    ToolTip=active?"Отменить проверку":"Проверить HTTPS через этот сервер",
                    Tag=profile.Id, Margin=new Thickness(0,0,10,0),
                    IsEnabled=!snapshotBusy || active
                };
                System.Windows.Automation.AutomationProperties.SetName(ping,(active?"Отменить проверку ":"Пинг ")+profile.Name);
                ping.Click+=async (_,_)=>
                {
                    if (snapshotBusy)
                    {
                        if (probingProfileId==profile.Id) snapshotCancel?.Cancel();
                        return;
                    }
                    await RunProbe([profile],null,profile.Id);
                };
                Grid.SetColumn(ping,1);
                row.Children.Add(ping);
            }
            var pick=new Button{Content=backend.ModernProfile?.Id==profile.Id?"Выбран":"Выбрать"};pick.Click+=(_,_)=>{try{backend.ModernAuto(false,backend.ModernStore.Settings.AutoZapret);backend.ModernSelect(profile);RefreshFromBackend();RefreshProfiles();}catch(Exception ex){Toast(ex.Message);}};Grid.SetColumn(pick,row.ColumnDefinitions.Count-1);row.Children.Add(pick);ProfileRows.Children.Add(row);
        }
    }
    bool snapshotBusy;
    string? probingProfileId;
    CancellationTokenSource? snapshotCancel;
    void SnapshotButtonState(bool running,bool finished=false)
    {
        ProfileProbeButton.Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(running?"#733A3A":finished?"#28523B":"#293E50"));
        ProfileProbeButton.BorderBrush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(running?"#AE6767":finished?"#528368":"#4B697E"));
        ProfileProbeButton.Content=running?"Отменить проверку":finished?"Проверка завершена":"Проверить подключения";
    }
    async void ProbeServers(object sender,RoutedEventArgs e)
    {
        if(snapshotBusy){snapshotCancel?.Cancel();return;}
        string group=GroupChoice.SelectedItem?.ToString()??"Все группы";
        var profiles=backend.ModernStore.Profiles.Where(p=>legacyUi||IsOrbitServer(p)).Where(p=>((group=="Все группы"||group=="Без группы"&&p.SubscriptionGroup.Length==0||p.SubscriptionGroup==group)&&(ProfileCoreFilter.SelectedIndex==0||p.Core==ProfileCoreFilter.SelectedValue?.ToString()))).ToArray();
        await RunProbe(profiles, null);
    }

    async Task RunProbe(Profile[] profiles, string? groupName, string? profileId=null)
    {
        if (snapshotBusy || leaving) return;
        snapshotBusy = true;
        probingGroup = groupName;
        probingProfileId = profileId;
        groupCompleted = 0;
        groupTotal = profiles.Length;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        snapshotCancel = cancel;
        bool finished = false;
        try
        {
            SnapshotButtonState(true);
            if (currentPage==1) RefreshProfiles();
            if (!legacyUi) RefreshOrbitTree();
            IEnumerable<Profile[]> batches = groupName == null || profiles.Length == 0
                ? new[] { profiles } : profiles.Chunk(256);
            foreach (var batch in batches)
            {
                cancel.Token.ThrowIfCancellationRequested();
                await ServerPicker.MeasureProfiles(backend.ModernStore, batch, r => Dispatcher.Invoke(() =>
                {
                    groupCompleted++;
                    RefreshProfiles();
                    if (!legacyUi) RefreshOrbitTree();
                    Toast(r.Profile.Name+": "+r.Result);
                }), cancel.Token);
            }
            finished=true;Toast("");
        }
        catch(OperationCanceledException){Toast("Проверка отменена");}
        catch(Exception ex){Toast(ex.Message);}
        finally
        {
            snapshotBusy = false;
            probingGroup = null;
            probingProfileId = null;
            snapshotCancel = null;
            SnapshotButtonState(false, finished && profileId==null);
            if (!leaving && currentPage==1) RefreshProfiles();
            if (!legacyUi && !leaving) RefreshOrbitTree();
        }
    }
    void LoadConnectionSnapshots()
    {
        foreach(var profile in backend.ModernStore.Profiles)
        {
            var snapshot=ConnectionSnapshots.Get(backend.ModernStore,profile);
            if(snapshot==null)continue;
            latencyMilliseconds[profile.Id]=snapshot.AverageMilliseconds;
            latencyResults[profile.Id]=snapshot.Summary+(snapshot.Fresh?"":" · устарел");
        }
    }

    void RecordLatency(ServerLatency result)
    {
        if(result.ProfileId.Length==0)return;
        if(!latencyMilliseconds.TryGetValue(result.ProfileId,out var previous)||result.Milliseconds is long current&&(!previous.HasValue||current<previous.Value))
        {latencyMilliseconds[result.ProfileId]=result.Milliseconds;latencyResults[result.ProfileId]=result.Result;}
    }
    void AddGroup(object sender,RoutedEventArgs e)
    {
        string name=GroupName.Text.Trim();if(name.Length is <1 or >40||name is "Все группы" or "Без группы"){Toast("Укажи название группы от 1 до 40 символов.");return;}
        if(!backend.ModernStore.Settings.SubscriptionGroups.Contains(name,StringComparer.OrdinalIgnoreCase))backend.ModernStore.Settings.SubscriptionGroups.Add(name);Save();RefreshGroups();GroupChoice.SelectedItem=name;GroupName.Clear();
    }
    void RefreshSubscriptionClick(object sender,RoutedEventArgs e)=>backend.SidebarSubscription(sender,e);
    void ImportProfiles(object sender,RoutedEventArgs e)=>backend.ModernImport((Button)sender);
    void EditGroups(object sender,RoutedEventArgs e)=>backend.ModernGroups();
    void AddApplication(object sender,RoutedEventArgs e)=>OpenRuleEditor(null,"process_path");
    void SettingsChanged(object sender,RoutedEventArgs e){if(!initialized||loadingUi)return;try{backend.ModernAuto(AutoServer.IsChecked==true,AutoStrategy.IsChecked==true);}catch(Exception ex){Toast(ex.Message);}}
    void MotionChanged(object sender,RoutedEventArgs e){if(!initialized)return;state.Motion=MotionChoice.IsChecked==true;App.Motion=state.Motion;BrandTitle.AnimationEnabled=App.Motion;UpdateCityMotion();Save();}
    void CityMotionChanged(object sender,RoutedEventArgs e){if(!initialized)return;state.CityMotion=CityMotionChoice.IsChecked==true;UpdateCityMotion();Save();}
    void UpdateCityMotion(){if(!legacyUi){UpdateOrbitPlayback();return;}CityBackdrop.AnimationEnabled=IsVisible&&WindowState!=WindowState.Minimized&&state.CityMotion&&App.Motion;}
    void GlassChanged(object sender,RoutedEventArgs e){if(!initialized)return;state.Glass=GlassChoice.IsChecked==true;ApplyGlass();Save();}
    void ApplyGlass()
    {
        int dark=1,corner=2;var handle=new WindowInteropHelper(this).Handle;DwmSetWindowAttribute(handle,20,ref dark,4);DwmSetWindowAttribute(handle,33,ref corner,4);
        if(!legacyUi){Background=Brushes.Black;Shell.Background=Brushes.Black;BackdropShade.Visibility=Visibility.Collapsed;return;}
        Background=Brushes.Transparent;bool glass=state.Glass&&!SystemParameters.HighContrast;CityBackdrop.Visibility=glass?Visibility.Visible:Visibility.Collapsed;BackdropShade.Visibility=glass?Visibility.Visible:Visibility.Collapsed;Shell.Background=new SolidColorBrush(glass?Color.FromArgb(18,13,15,20):Color.FromRgb(15,17,23));MaterialLabel.Text=glass?"Белый ASCII · чёрный фон":"Плотный фон";
    }
    static void FadeIn(FrameworkElement element,double offset=0,int duration=180){if(App.Motion)element.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(duration)));}
    void ToggleAdvanced(object sender,RoutedEventArgs e){AdvancedPanel.Visibility=AdvancedPanel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;}
    string? lastJournal;
    void OpenJournal(string query)
    {
        JournalHistory.IsChecked=false;
        ErrorsOnly.IsChecked=false;
        JournalQuery.Text=query;
        JournalPanel.Visibility=Visibility.Visible;
        lastJournal=null;
        RefreshJournal();
        JournalQuery.Focus();
        JournalQuery.SelectAll();
        Journal.ScrollToHome();
    }
    void ToggleJournal(object sender,RoutedEventArgs e)
    {
        if(JournalPanel.Visibility==Visibility.Visible) JournalPanel.Visibility=Visibility.Collapsed;
        else OpenJournal("");
    }
    void JournalKey(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(e.Key!=System.Windows.Input.Key.Escape)return;
        JournalPanel.Visibility=Visibility.Collapsed;
        e.Handled=true;
    }
    void FilterJournal(object sender,RoutedEventArgs e)
    {
        lastJournal=null;
        if(JournalPanel?.IsVisible==true){RefreshJournal();Journal.ScrollToHome();}
    }
    string? savedLog;
    async void HistoryClick(object sender,RoutedEventArgs e)
    {
        if(JournalHistory.IsChecked==true)
        {
            JournalHistory.IsEnabled=false;
            savedLog=null;
            Journal.Clear();
            JournalCount.Text="Читаю записи…";
            try { savedLog=await Task.Run(ReadRecentJournal); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
                JournalCount.Text="Не удалось прочитать файлы журнала. Сними отметку, чтобы увидеть текущий запуск.";
                return;
            }
            finally { JournalHistory.IsEnabled=true; }
        }
        FilterJournal(sender,e);
    }
    static string ReadRecentJournal()
    {
        var result=new StringBuilder();
        foreach(var row in ProgramJournal.Snapshot())
        {
            try
            {
                using var doc=System.Text.Json.JsonDocument.Parse(row);
                var root=doc.RootElement;
                if(root.ValueKind==System.Text.Json.JsonValueKind.Object &&
                    root.TryGetProperty("time",out var time) && time.ValueKind==System.Text.Json.JsonValueKind.String &&
                    time.TryGetDateTimeOffset(out var stamp) &&
                    root.TryGetProperty("message",out var text) && text.ValueKind==System.Text.Json.JsonValueKind.String)
                    result.AppendLine($"{stamp.LocalDateTime:dd.MM HH:mm:ss}  {ProgramJournal.Clean(text.GetString()!).ReplaceLineEndings(" ")}");
            }
            catch(System.Text.Json.JsonException) { }
        }
        return result.ToString();
    }
    void RefreshJournal()
    {
        var log=JournalHistory.IsChecked==true ? savedLog : backend.ModernLog;
        if(log==null)return;
        if(lastJournal==log)return;
        lastJournal=log;
        var query=JournalQuery.Text.Trim();
        var rows=log.Split(["\r\n","\n"],StringSplitOptions.RemoveEmptyEntries)
            .Where(line=>line.Contains(query,StringComparison.OrdinalIgnoreCase)
                && (ErrorsOnly.IsChecked!=true || IsFailure(line))).Reverse().ToArray();
        JournalCount.Text=rows.Length==0 ? (log.Length==0 ? "Записей пока нет" : "Совпадений нет. Измени запрос или отключи фильтр.") : $"{(JournalHistory.IsChecked==true ? "С диска" : "Текущий запуск")} · записей {rows.Length} · сначала новые";
        var text=string.Join(Environment.NewLine,rows);
        if(Journal.Text!=text)Journal.Text=text;
    }
    static bool IsFailure(string line)=>System.Text.RegularExpressions.Regex.IsMatch(line,
        @"ошибк|не удалось|отклон|сбой|отложено|недоступ|исключение|failed|error|fatal|denied|timeout|exception",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    void OpenSettings(object sender,RoutedEventArgs e)=>SelectPage(3);
    void ShowAdvanced(int tab)
    {
        CancelPageExit();if(!legacyUi){ShowOrbitSettings(false);OrbitConnectionPage.Visibility=Visibility.Collapsed;OrbitHome.Visibility=Visibility.Collapsed;OrbitContentArea.Visibility=Visibility.Visible;UpdateOrbitPlayback();}
        WakeQuietMode();Scroller.Visibility=Visibility.Collapsed;AdvancedHost.Visibility=Visibility.Visible;
        if(!AdvancedTabs.Contains(tab))tab=1;
        var index=Array.IndexOf(AdvancedTabs,tab);AdvancedSection.SelectedIndex=index>=0?index:0;backend.ModernOpen(tab);backend.ModernRestyle();
    }
    void OpenAdvanced(object sender,RoutedEventArgs e)=>ShowAdvanced(1);
    void OpenStartup(object sender,RoutedEventArgs e)
    {
        SelectPage(3);LoadModernStartup();StartupPanel.Visibility=Visibility.Visible;StartupPanel.BringIntoView();
    }
    void OpenUpdates(object sender,RoutedEventArgs e)=>ShowAdvanced(6);
    void BackToPanel(object sender,RoutedEventArgs e)
    {
        bool returnToSettings = settingsDetail;
        SelectPage(currentPage);
        RefreshFromBackend();
        if (returnToSettings) ShowOrbitSettings(true);
    }
    async void ApplyRules(object sender,RoutedEventArgs e){try{await backend.ModernApplyRoutes();if(backend.ModernProfile!=null)pendingRules.Remove(backend.ModernSession.ActiveProfile?.Id??backend.ModernProfile.Id);Toast("Правила применены.");}catch(Exception ex){Toast(ex.Message);}}
    readonly System.Windows.Threading.DispatcherTimer noticeTimer=new(){Interval=TimeSpan.FromSeconds(6)};
    void ClearNotice(object? sender,EventArgs e)
    {
        noticeTimer.Stop();
        Notice.Text="";
    }
    void Toast(string text)
    {
        noticeTimer.Stop();
        Notice.Text=ProgramJournal.Clean(text);
        if(Notice.Text.Length==0)return;
        noticeTimer.Tick-=ClearNotice;
        noticeTimer.Tick+=ClearNotice;
        noticeTimer.Start();
    }
    void Save()
    {
        var p=backend.ModernStore.Settings;p.InterfaceMotion=state.Motion;p.AsciiBackground=state.CityMotion;p.GraphiteGlass=state.Glass;p.QuietMode=state.QuietMode;p.TrayEnabled=state.TrayEnabled;
        try{backend.ModernStore.Save();}catch(Exception ex){Toast(ex.Message);}
    }

    void Minimize(object sender,RoutedEventArgs e)=>HideToTray();
    void Maximize(object sender,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    void ClosePreview(object sender,RoutedEventArgs e)=>Close();
}
