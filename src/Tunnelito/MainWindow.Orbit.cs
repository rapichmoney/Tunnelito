using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Tunnelito.Orbit;

namespace Tunnelito;
public partial class MainWindow
{
    readonly Dictionary<string,Button> orbitRows=[];
    readonly HashSet<string> orbitCollapsed=[];
    readonly Dictionary<FrameworkElement,int> orbitTransitions=[];
    string orbitComponent="vpn",orbitTreeKey="",orbitDisplayId="";
    bool orbitRequestBusy;
    bool welcomeMenuOpen;

    static bool IsOrbitServer(Profile p) => p.Core != "zapret" && !Workspace.IsStarter(p);

    void ToggleWelcomeMenu(object sender, RoutedEventArgs e)
    {
        welcomeMenuOpen = !welcomeMenuOpen;
        UpdateWelcomeSidebar();
    }

    void WelcomeHome(object sender, RoutedEventArgs e)
    {
        welcomeMenuOpen = false;
        orbitComponent = "vpn";
        SelectPage(0);
        RefreshOrbit();
        WelcomePaste.Focus();
    }

    void UpdateWelcomeSidebar()
    {
        bool onWelcome = OrbitWelcome.Visibility == Visibility.Visible && OrbitHome.Visibility == Visibility.Visible;
        bool visible = !onWelcome || welcomeMenuOpen;
        OrbitSidebar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        OrbitAddFirst.Visibility = onWelcome || OrbitEmptyLibrary.Visibility != Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        WelcomeMenu.Visibility = onWelcome ? Visibility.Visible : Visibility.Collapsed;
        WelcomeMenuLabel.Text = welcomeMenuOpen ? "Скрыть меню" : "Меню";
        System.Windows.Automation.AutomationProperties.SetName(WelcomeMenu, WelcomeMenuLabel.Text);
    }
    bool OrbitMotion=>initialized&&UiMotion.Enabled;
    void InitializeOrbit()
    {
        InitializeInterfaceChoice();if(legacyUi)return;
        OrbitSettingsDrawer.Visibility=Visibility.Collapsed;
        OrbitHome.IsVisibleChanged += (_, _) => UpdateWelcomeSidebar();
        SetOrbitBackground(backend.ModernStore.Settings.OrbitBackground,false);
    }
    static string OrbitGroup(Profile p)=>p.SubscriptionGroup.Length>0?p.SubscriptionGroup:p.SubscriptionId.Length>0?"Подписка":"Мои конфигурации";
    Place? OrbitPlace(Profile? profile)
    {
        if(profile==null)return null;
        string code=backend.ModernStore.Settings.ServerCountries?.GetValueOrDefault(profile.Id)??"";
        return Locations.Countries.FirstOrDefault(c=>c.Code==code)??Locations.Detect(profile.Name);
    }
    void RefreshOrbit()
    {
        if(legacyUi)return;
        var store=backend.ModernStore;var session=backend.ModernSession;bool running=session.ProxyRunning,busy=backend.ModernBusy||orbitRequestBusy;
        bool hasServers = store.Profiles.Any(IsOrbitServer);
        bool welcome = !running && orbitComponent == "vpn" && !hasServers;
        if (hasServers) welcomeMenuOpen = false;
        OrbitEmptyLibrary.Visibility = hasServers ? Visibility.Collapsed : Visibility.Visible;
        OrbitServerTools.Visibility = hasServers ? Visibility.Visible : Visibility.Collapsed;
        OrbitServerTree.Visibility = OrbitServerTools.Visibility;
        OrbitProfileFilters.Visibility = OrbitServerTools.Visibility;
        OrbitShareProfile.Visibility = OrbitServerTools.Visibility;
        OrbitNoProfiles.Visibility = OrbitEmptyLibrary.Visibility;

        OrbitWelcome.Visibility = welcome ? Visibility.Visible : Visibility.Collapsed;
        UpdateWelcomeSidebar();
        OrbitWelcome.IsEnabled = !busy;
        OrbitConnectionControls.Visibility = welcome ? Visibility.Collapsed : Visibility.Visible;
        OrbitPresetChoice.Visibility = welcome ? Visibility.Collapsed : Visibility.Visible;
        var profile=running?session.ActiveProfile:backend.ModernProfile;
        if (!running && profile != null && !IsOrbitServer(profile)) profile = null;
        string treeKey=string.Join('|',store.Profiles.Where(IsOrbitServer).Select(p=>p.Id+":"+p.Name+":"+p.SubscriptionGroup+":"+p.Core));
        if(treeKey!=orbitTreeKey){orbitTreeKey=treeKey;RefreshOrbitTree();}
        ChangeLabel(OrbitSelectedName,orbitComponent=="zapret"?"zapret":!running&&store.Settings.AutoServer?"Автовыбор сервера":profile?.Name??(hasServers?"Выбери сервер":"Добавь сервер или подписку"));
        string transport=session.ActiveTransport;
        string mode=!running?"off":transport.StartsWith("TUN",StringComparison.Ordinal)?"tun":"proxy";
        bool active=orbitComponent=="vpn"?running:session.ZapretRunning;
        bool unavailable = active && orbitComponent != "zapret" && health.Unavailable && observedCore == session.Proxy;
        OrbitIndicator.Fill=OrbitModeStatus.Foreground=new SolidColorBrush(unavailable ? Color.FromRgb(230,185,113) : active?Color.FromRgb(117,199,147):Color.FromRgb(144,144,144));
        var state = busy ? (active ? "Меняю подключение…" : "Подключаемся…") :
            !active ? "Выключен" : orbitComponent == "zapret" ? "winws запущен" :
            store.Settings.RoutingPreset == "direct" ? "Прямой маршрут" :
            unavailable ? (health.WaitingForNetwork ? "Ожидание сети" : "Сервер не отвечает") :
            observedCore == session.Proxy && httpsVerified ? "HTTPS через прокси проверен" :
            session.ActiveProxy == null ? "Ядро запущено · HTTPS не проверен" : "Проверяю доступ по HTTPS…";
        ChangeLabel(OrbitModeStatus, state);
        OrbitSelectedCard.ToolTip=orbitComponent=="vpn"?(profile?.Name??"")+"\n"+transport:"Обход DPI без смены IP\n"+originMessage;
        var place=orbitComponent=="vpn"?OrbitPlace(profile):originLocation?.Place;OrbitSelectedFlag.Code=place?.Code??"";
        OrbitServerGroup.Text=orbitComponent=="vpn"?(profile==null?"":OrbitGroup(profile)):store.Settings.ZapretDiscordOnly?"Discord и правила zapret":"Все подходящие подключения";
        OrbitScene.Focus(place,orbitComponent=="zapret");OrbitScene.Connected=active&&!unavailable&&!session.Busy;
        OrbitLocationHeading.Text=orbitComponent=="vpn"?"Расположение сервера":"Исходное подключение";
        OrbitLocationAction.Content=orbitComponent=="vpn"?"Выбрать страну…":"Обновить положение";
        OrbitLocationDescription.Text=orbitComponent=="vpn"?place?.Country??"Страна не определена. Можно выбрать её вручную.":place?.Country??originMessage;
        OrbitLocationDescription.ToolTip=orbitComponent=="vpn"?"На карте отмечена страна выбранного сервера.":"Место определяется по IP обычного подключения. Данные провайдера могут отличаться от фактического положения устройства.";
        if(orbitComponent=="zapret"&&place==null)OrbitServerGroup.Text=locatingOrigin?"Определяем исходное положение…":"Исходное положение не определено";
        OrbitProxy.Content=profile?.Core=="mihomo"?"Конфиг":"Прокси";
        OrbitProxy.ToolTip=profile?.Core=="mihomo"?"Запустить исходную конфигурацию mihomo":"Включить системный прокси";
        OrbitOff.IsEnabled=!busy;OrbitProxy.IsEnabled=!busy&&profile!=null;OrbitTun.IsEnabled=!busy&&profile?.Core=="sing-box";
        OrbitModeStatus.ToolTip = orbitComponent == "vpn" && profile?.Core == "Xray" &&
            backend.ModernStore.Settings.RoutingPreset == "rules" &&
            backend.ModernStore.Settings.SharedQuickRoutes?.Any(rule => rule.Kind is "process_name" or "process_path") == true
            ? "В режиме системного прокси Xray применяет правила доменов и IP. Для сохранённых правил по EXE выбери sing-box с TUN."
            : null;
        OrbitTun.ToolTip=profile?.Core=="sing-box"?"TUN — перехват трафика приложений":"TUN доступен для sing-box. Для Xray используется системный прокси.";
        OrbitZapretPower.IsEnabled=!busy;OrbitZapretPower.Content=session.ZapretRunning?"Выключить zapret":"Включить zapret";
        OrbitVpnModes.Visibility=orbitComponent=="vpn"?Visibility.Visible:Visibility.Collapsed;OrbitZapretPower.Visibility=orbitComponent=="zapret"?Visibility.Visible:Visibility.Collapsed;
        OrbitPaint(OrbitVpnTab,BackgroundProperty,orbitComponent=="vpn"?"#303030":"#101010");OrbitPaint(OrbitZapretTab,BackgroundProperty,orbitComponent=="zapret"?"#303030":"#101010");
        PositionOrbitMode(mode);
        OrbitPresetChoice.Content=RoutingPresets.Label(store.Settings.RoutingPreset);
        OrbitUpdateStatus.Text=backend.ModernHasUpdate?"Доступна версия "+backend.ModernUpdateVersion:"Tunnelito "+AppUpdates.CurrentVersion+" · GitHub";
        foreach(var pair in orbitRows)
        {
            bool selected=pair.Key==backend.ModernProfile?.Id;
            OrbitPaint(pair.Value,BackgroundProperty,selected?"#303030":"#00000000");OrbitPaint(pair.Value,BorderBrushProperty,selected?"#4D4D4D":"#00000000");
            if(pair.Value.Content is Grid grid&&grid.Children.OfType<TextBlock>().FirstOrDefault() is TextBlock latency)latency.Text=latencyResults.GetValueOrDefault(pair.Key,"");
        }
        orbitDisplayId=profile?.Id??"";
    }
    void WelcomeFile(object sender, RoutedEventArgs e) => backend.ImportFromDisk();
    void OrbitSearchChanged(object sender,TextChangedEventArgs e){if(initialized&&!legacyUi)RefreshOrbitTree();}
    string? probingGroup;
    int groupCompleted, groupTotal;
    Profile[] GroupTargets(string name) => backend.ModernStore.Profiles
        .Where(p => IsOrbitServer(p) && OrbitGroup(p) == name).ToArray();

    void RefreshOrbitTree()
    {
        LoadConnectionSnapshots();
        if(legacyUi)return;OrbitServerTree.Children.Clear();orbitRows.Clear();string query=OrbitServerSearch.Text.Trim();
        foreach(var group in backend.ModernStore.Profiles.Where(p=>IsOrbitServer(p)&&(query.Length==0||p.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase)||OrbitGroup(p).Contains(query,StringComparison.CurrentCultureIgnoreCase))).GroupBy(OrbitGroup).OrderBy(g=>g.Key=="Мои конфигурации"?1:0))
        {
            var box=new StackPanel{Margin=new Thickness(0,0,0,8)};OrbitServerTree.Children.Add(box);
            var body=new StackPanel{ClipToBounds=true};bool open=!orbitCollapsed.Contains(group.Key)||query.Length>0;body.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            var header=new Grid();header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var arrow=new System.Windows.Shapes.Path{Data=Geometry.Parse("M1,1 L5,5 L1,9"),Width=5,Height=9,Stretch=Stretch.Uniform,Stroke=new SolidColorBrush(Color.FromRgb(137,137,137)),StrokeThickness=1.3,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,RenderTransformOrigin=new Point(.5,.5),RenderTransform=new RotateTransform(open?90:0)};
            var title=new TextBlock{Text=group.Key,FontSize=12,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};header.Children.Add(title);
            var count=new TextBlock{Text=group.Count().ToString(),FontSize=11,Foreground=(Brush)FindResource("Muted"),VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(count,1);header.Children.Add(count);
            var strip = new DockPanel();
            var toggle = new Button
            {
                Content = arrow, Style = (Style)FindResource("Plain"), Width = 32, MinWidth = 0,
                Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center,
                ToolTip = open ? "Свернуть группу" : "Раскрыть группу"
            };
            strip.Children.Add(toggle);
            toggle.Click += (_, _) =>
            {
                bool expand = body.Visibility != Visibility.Visible;
                if (expand) orbitCollapsed.Remove(group.Key); else orbitCollapsed.Add(group.Key);
                body.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                ((RotateTransform)arrow.RenderTransform).Angle = expand ? 90 : 0;
                toggle.ToolTip = expand ? "Свернуть группу" : "Раскрыть группу";
                if (expand) UiMotion.Enter(body, 4);
            };
            bool active = probingGroup == group.Key;
            if (active)
            {
                count.Text = $"{groupCompleted}/{groupTotal}";
                count.Foreground = Brushes.LightCoral;
            }
            count.Margin = new Thickness(6,0,0,0);
            var heading = new Button
            {
                Content=header, Style=(Style)FindResource("Plain"),
                HorizontalContentAlignment=HorizontalAlignment.Stretch, Padding=new Thickness(0,9,10,9),
                ToolTip="Нажми, чтобы раскрыть или свернуть группу. Правая кнопка — пинг группы."
            };
            System.Windows.Automation.AutomationProperties.SetName(heading,group.Key);
            System.Windows.Automation.AutomationProperties.SetName(toggle,"Раскрыть или свернуть "+group.Key);
            heading.Click+=(_,_)=>toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu=new ContextMenu();
            var ping=new MenuItem{Header=active?"Отменить проверку":"Пинг группы",IsEnabled=!snapshotBusy || active};
            var cancel=snapshotCancel;
            ping.Click+=async (_,_)=>{
                if(active)
                {
                    if(ReferenceEquals(cancel,snapshotCancel))cancel?.Cancel();
                    return;
                }
                if(!snapshotBusy)await RunProbe(GroupTargets(group.Key),group.Key);
            };
            menu.Items.Add(ping);
            foreach (var source in backend.ModernStore.Settings.Subscriptions.Where(s =>
                group.Any(profile => profile.SubscriptionId == s.Id)))
            {
                var remove = new MenuItem { Header = "Удалить подписку «" + source.Group + "»" };
                remove.Click += (_, _) => { backend.RemoveSavedServer(null, source); RefreshFromBackend(); };
                menu.Items.Add(remove);
            }
            strip.ContextMenu=menu;
            heading.ContextMenu=menu;
            toggle.ContextMenu=menu;
            strip.Children.Add(heading);
            box.Children.Add(strip);
            box.Children.Add(body);
            foreach(var profile in ServerLatencyOrder.Sort(group,latencyMilliseconds,backend.ModernStore.Settings.ServerLatencyDescending))
            {
                var row=new Grid();row.ColumnDefinitions.Add(new(){Width=new GridLength(32)});row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
                row.Children.Add(new CountryFlag{Code=OrbitPlace(profile)?.Code??"",VerticalAlignment=VerticalAlignment.Center});
                var text=new StackPanel{Margin=new Thickness(6,0,0,0)};text.Children.Add(new TextBlock{Text=profile.Name,FontSize=13,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis});text.Children.Add(new TextBlock{Text=profile.Core,FontSize=10,Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(0,3,0,0)});Grid.SetColumn(text,1);row.Children.Add(text);
                var report=ConnectionSnapshots.Get(backend.ModernStore,profile);
                string summary=report is null?latencyResults.GetValueOrDefault(profile.Id,""):report.Error.Length>0?"Ошибка проверки":report.Summary;
                var latency=new TextBlock{Text=summary,ToolTip=report?.Details,MaxWidth=190,MaxHeight=32,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=11,Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(0,4,0,0)};text.Children.Add(latency);
                var pick=new Button{Content=row,Style=(Style)FindResource("Plain"),HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(12,9,10,9),Margin=new Thickness(0,1,0,1),Tag=profile.Id,ToolTip=ConnectionSnapshots.Get(backend.ModernStore,profile)?.Details??profile.Name};pick.Click+=async(_,_)=>await OrbitSelectServer(profile);System.Windows.Automation.AutomationProperties.SetName(pick,"Выбрать сервер: "+profile.Name);body.Children.Add(pick);orbitRows[profile.Id]=pick;
                var actions = new ContextMenu();
                var remove = new MenuItem { Header = "Удалить профиль" };
                remove.Click += (_, _) => { backend.RemoveSavedServer(profile, null); RefreshFromBackend(); };
                actions.Items.Add(remove);
                pick.ContextMenu = actions;
            }
        }
        if(OrbitServerTree.Children.Count==0)OrbitServerTree.Children.Add(new TextBlock{Text="Ничего не найдено",Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(12)});
    }
    async Task OrbitSelectServer(Profile profile)
    {
        try{if(backend.ModernBusy||orbitRequestBusy)return;backend.ModernAuto(false,backend.ModernStore.Settings.AutoZapret);if(!backend.ModernSelect(profile))return;if(backend.ModernSession.ProxyRunning){orbitRequestBusy=true;RefreshOrbit();await backend.ModernVerifyServer(profile);await backend.ModernSession.SwitchProfile(profile);}SelectPage(0);}
        catch(Exception ex)
        {
            ServerNotice(BuildEdition.Developer ? ex.Message : ex switch
            {
                TimeoutException => "Сервер не ответил вовремя. Повтори попытку или выбери другой сервер.",
                System.Net.Sockets.SocketException => "Не удалось подключиться. Проверь сеть и адрес сервера.",
                UnauthorizedAccessException => "Windows запретила доступ. Проверь права на файлы Tunnelito.",
                System.IO.FileNotFoundException => "Файл подключения не найден. Проверь профиль и установку ядра.",
                _ => ex.Message
            });
        }
        finally{orbitRequestBusy=false;RefreshFromBackend();}
    }
    async void OrbitVpnModeClick(object sender,RoutedEventArgs e)
    {
        if (Equals(((Button)sender).Tag, "tun") && RestartForAdmin()) return;
        if(orbitRequestBusy||backend.ModernBusy)return;orbitRequestBusy=true;RefreshOrbit();
        try{await backend.ModernSetVpnMode(((Button)sender).Tag.ToString()!);}
        catch(Exception ex)
        {
            ServerNotice(BuildEdition.Developer ? ex.Message : ex switch
            {
                TimeoutException => "Сервер не ответил вовремя. Повтори попытку или выбери другой сервер.",
                System.Net.Sockets.SocketException => "Не удалось подключиться. Проверь сеть и адрес сервера.",
                UnauthorizedAccessException => "Windows запретила доступ. Проверь права на файлы Tunnelito.",
                System.IO.FileNotFoundException => "Файл подключения не найден. Проверь профиль и установку ядра.",
                _ => ex.Message
            });
        }
        finally{orbitRequestBusy=false;RefreshFromBackend();}
    }
    async void OrbitComponentClick(object sender,RoutedEventArgs e){var next=((Button)sender).Tag.ToString()!;if(next==orbitComponent)return;orbitComponent=next;RefreshOrbit();UiMotion.Enter(OrbitConnectionControls,next=="vpn"?-9:9,true);if(orbitComponent=="zapret")await RefreshOrigin();}
    void OrbitAutoClick(object sender,RoutedEventArgs e){try{backend.ModernAuto(!backend.ModernStore.Settings.AutoServer,backend.ModernStore.Settings.AutoZapret);RefreshFromBackend();}catch(Exception ex){Toast(ex.Message);}}
    void OrbitRevealServer(object sender,RoutedEventArgs e)
    {
        if(orbitComponent=="zapret"){_=RefreshOrigin(true);return;}
        var profile=backend.ModernSession.ActiveProfile??backend.ModernProfile;if(profile==null||!IsOrbitServer(profile)){SelectPage(1);return;}
        orbitCollapsed.Remove(OrbitGroup(profile));OrbitServerSearch.Clear();RefreshOrbitTree();orbitRows.GetValueOrDefault(profile.Id)?.BringIntoView();
    }
    void OrbitPasteSubscription(object sender,RoutedEventArgs e)=>PasteFromClipboard(sender,e);
    void OrbitSettingsClick(object sender,RoutedEventArgs e)=>ShowOrbitSettings(OrbitSettingsDrawer.Visibility!=Visibility.Visible||!OrbitSettingsDrawer.IsHitTestVisible);
    EventHandler? drawerFrame;
    void StopDrawerFrames()
    {
        if (drawerFrame==null) return;
        CompositionTarget.Rendering-=drawerFrame;
        drawerFrame=null;
    }
    void ShowOrbitSettings(bool show)
    {
        if (legacyUi) { if (show) SelectPage(3); return; }
        var drawer=OrbitSettingsDrawer;
        bool hidden=drawer.Visibility!=Visibility.Visible;
        if (show==(!hidden && drawer.IsHitTestVisible)) return;
        StopDrawerFrames();
        if (show)
        {
            CancelPageExit();
            if (hidden)
            {
                LoadSharedConnection();
                LoadModernStartup();
                StartupPanel.Visibility=Visibility.Visible;
                SettingsPage.Visibility=Visibility.Visible;
            }
        }
        if (OrbitHome.IsVisible) PauseScene();
        var shift=drawer.RenderTransform as TranslateTransform ?? new TranslateTransform();
        drawer.RenderTransform=shift;
        double width=drawer.Width;
        double start=hidden ? width : shift.X;
        double end=show ? 0 : width;
        shift.X=start;
        drawer.IsHitTestVisible=show;
        drawer.Visibility=Visibility.Visible;
        UpdateOrbitPlayback();

        void Finish()
        {
            StopDrawerFrames();
            shift.X=end;
            drawer.CacheMode=null;
            if (!show) drawer.Visibility=Visibility.Collapsed;
            UpdateOrbitPlayback();
        }
        if (!OrbitMotion || Math.Abs(start-end)<1) { Finish(); return; }

        drawer.CacheMode ??= new BitmapCache { EnableClearType=true, SnapsToDevicePixels=true };
        double duration=Math.Max(90,(show?320:245)*Math.Sqrt(Math.Abs(start-end)/width));
        double elapsed=0;
        TimeSpan? previous=null;
        drawerFrame=(_,args)=>
        {
            if (!OrbitMotion || !IsVisible || WindowState==WindowState.Minimized) { Finish(); return; }
            var now=((RenderingEventArgs)args).RenderingTime;
            // Do not skip the middle of the slide after a slow layout or a missed frame.
            if (previous is {} last) elapsed+=Math.Clamp((now-last).TotalMilliseconds,0,48);
            previous=now;
            if (elapsed>=duration) { Finish(); return; }
            double progress=.5-.5*Math.Cos(Math.PI*elapsed/duration);
            shift.X=start+(end-start)*progress;
        };
        CompositionTarget.Rendering+=drawerFrame;
    }
    void OrbitOpenConnection(object sender,RoutedEventArgs e)
    {
        CancelPageExit();ShowOrbitSettings(false);LoadSharedConnection();LoadZapretStrategies();OrbitHome.Visibility=Visibility.Collapsed;OrbitContentArea.Visibility=Visibility.Collapsed;OrbitLayer(OrbitConnectionPage,true);backend.ModernConnectionsVisible=false;UpdateOrbitPlayback();
    }
    void OrbitBackgroundClick(object sender,RoutedEventArgs e)=>SetOrbitBackground(((Button)sender).Tag.ToString()!,true);
    void SetOrbitBackground(string value,bool save)
    {
        if(legacyUi)return;if(value is not ("earth" or "space" or "ascii" or "none"))value="earth";
        backend.ModernStore.Settings.OrbitBackground=value;OrbitScene.Scene=value is "earth" or "space"?value:"none";OrbitLayer(CityBackdrop,value=="ascii");CityMotionChoice.Visibility=value=="ascii"?Visibility.Visible:Visibility.Collapsed;
        MaterialLabel.Text=value switch{"earth"=>"Земля","space"=>"Космос","ascii"=>"ASCII-акулы",_=>"Чёрный фон"};if(save)Save();UpdateOrbitPlayback();
    }
    void UpdateOrbitPlayback(){if(legacyUi)return;bool home=IsVisible&&WindowState!=WindowState.Minimized&&!quiet&&OrbitHome.Visibility==Visibility.Visible;bool clear=OrbitHome.Visibility==Visibility.Visible && OrbitSettingsDrawer.Visibility!=Visibility.Visible;
        OrbitBackdrop.Visibility=clear?Visibility.Visible:Visibility.Hidden;
        home=home&&clear;
        bool animate=App.Motion&&home;OrbitScene.IsHitTestVisible=home;OrbitScene.AnimationEnabled=animate;CityBackdrop.AnimationEnabled=animate&&backend.ModernStore.Settings.AsciiBackground;}
    void OrbitConnectionLayout(object sender,SizeChangedEventArgs e){OrbitScene.ControlInset=Math.Max(240,e.NewSize.Height+54);OrbitScene.InvalidateVisual();}
    void OrbitModeTrackChanged(object sender,SizeChangedEventArgs e)=>PositionOrbitMode(!vpn?"off":backend.ModernSession.ActiveTransport.StartsWith("TUN",StringComparison.Ordinal)?"tun":"proxy");
    void PositionOrbitMode(string mode)
    {
        if(OrbitModeTrack==null||OrbitModeTrack.ActualWidth<1)return;double width=OrbitModeTrack.ActualWidth/3;OrbitModePill.Width=width;double target=width*(mode=="off"?0:mode=="proxy"?1:2);
        MoveMode(target);
    }
    void OrbitPresetClick(object sender,RoutedEventArgs e)
    {
        var menu=new ContextMenu();foreach(string preset in new[]{"rules","direct","proxy"}){var item=new MenuItem{Header=RoutingPresets.Label(preset),IsCheckable=true,IsChecked=backend.ModernStore.Settings.RoutingPreset==preset};item.Click+=(_,_)=>ChangePreset(new Button{Tag=preset},new RoutedEventArgs());menu.Items.Add(item);}menu.PlacementTarget=OrbitPresetChoice;menu.IsOpen=true;
    }
    void OrbitPickCountry(object sender,RoutedEventArgs e)
    {
        if(orbitComponent=="zapret"){_=RefreshOrigin(true);return;}
        var profile=backend.ModernProfile;if(profile==null){Toast("Выбери сервер.");return;}
        var window=new ThemedWindow{Title="Страна сервера",Width=460,Height=560,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};var list=new StackPanel{Margin=new Thickness(24)};window.Content=new ScrollViewer{Content=list};list.Children.Add(new TextBlock{Text="Выбери страну для отображения на карте. IP-адрес сервера не меняется.",Margin=new Thickness(0,0,0,16)});
        foreach(var country in Locations.Countries){var row=new StackPanel{Orientation=Orientation.Horizontal};row.Children.Add(new CountryFlag{Code=country.Code,Margin=new Thickness(0,0,12,0)});row.Children.Add(new TextBlock{Text=country.Country,VerticalAlignment=VerticalAlignment.Center});var pick=new Button{Content=row,HorizontalContentAlignment=HorizontalAlignment.Stretch};pick.Click+=(_,_)=>{backend.ModernStore.Settings.ServerCountries??=new();backend.ModernStore.Settings.ServerCountries[profile.Id]=country.Code;Save();window.Close();RefreshOrbitTree();RefreshOrbit();};list.Children.Add(pick);}window.ShowDialog();
    }
    void OrbitPaint(Control control,DependencyProperty property,string value)
    {
        var target=(Color)ColorConverter.ConvertFromString(value);var current=control.GetValue(property) as SolidColorBrush;if(current?.Color==target)return;
        var brush=new SolidColorBrush(current?.Color??target);control.SetValue(property,brush);if(OrbitMotion)brush.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(target,TimeSpan.FromMilliseconds(220)));else brush.Color=target;
    }
    void OrbitLayer(FrameworkElement element,bool show,double offset=0)
    {
        if(!show && element.Visibility == Visibility.Collapsed) return;
        bool opening = show && element.Visibility != Visibility.Visible;
        int stamp=orbitTransitions.GetValueOrDefault(element)+1;orbitTransitions[element]=stamp;if(element!=CityBackdrop)element.IsHitTestVisible=show;
        if(!OrbitMotion){if(element.RenderTransform is TranslateTransform t && !t.IsFrozen){t.BeginAnimation(TranslateTransform.XProperty,null);t.X=0;}element.BeginAnimation(OpacityProperty,null);element.Opacity=element==CityBackdrop ? .6 : 1;element.Visibility=show?Visibility.Visible:Visibility.Collapsed;return;}
        double target=element==CityBackdrop ? .6 : 1,from=element.Visibility==Visibility.Visible?element.Opacity:0;if(show)element.Visibility=Visibility.Visible;
        var opacity=new DoubleAnimation(from,show?target:0,TimeSpan.FromMilliseconds(show?235:175)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseInOut}};
        opacity.Completed+=(_,_)=>{if(orbitTransitions.GetValueOrDefault(element)!=stamp)return;element.BeginAnimation(OpacityProperty,null);element.Opacity=target;if(!show)element.Visibility=Visibility.Collapsed;};element.BeginAnimation(OpacityProperty,opacity);
        var shift=element.RenderTransform as TranslateTransform??new TranslateTransform();element.RenderTransform=shift;double x=opening?offset:shift.X;shift.X=show?0:offset;shift.BeginAnimation(TranslateTransform.XProperty,UiMotion.Curve(x,show?0:offset,show?235:175));
    }
}
