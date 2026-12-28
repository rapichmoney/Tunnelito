using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Tunnelito;

static class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr FindWindow(string className, string title);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetDlgItem(IntPtr dialog, int id);

    static void ConfirmTestRootPrompt()
    {
        foreach (var title in new[] { "Security Warning", "Предупреждение системы безопасности", "Корневое хранилище сертификатов", "Root Certificate Store" })
        {
            var dialog = FindWindow("#32770", title);
            if (dialog != IntPtr.Zero && GetWindowThreadProcessId(dialog, out var owner) != 0 &&
                owner == Environment.ProcessId)
            {
                var yes = GetDlgItem(dialog, 6);
                if (yes != IntPtr.Zero) PostMessage(dialog, 0x0111, (IntPtr)6, yes);
            }
        }
    }

    static int count;
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);count++;}
    static object? Call(object target,string name,params object?[] args)=>target.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(target,args);
    static void Pump(int ms=100){var frame=new DispatcherFrame();var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(ms)};timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);}
    static void Wait(Task task){while(!task.IsCompleted)Pump();task.GetAwaiter().GetResult();}
    static void AcceptRules(App app,MainWindow window,Action open)
    {
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};bool seen=false;
        timer.Tick+=(_,_)=>{var dialog=app.Windows.OfType<DomainBatchWindow>().FirstOrDefault();if(dialog==null)return;timer.Stop();seen=dialog.Owner==window;var add=Tree<Button>(dialog).Single(b=>b.Content?.ToString()=="Добавить выбранные");if(add.IsEnabled)add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));else dialog.Close();};
        timer.Start();try{open();}finally{timer.Stop();}Pump();Check(seen,"Export uses the domain preview rather than VPN profile import");
    }
    static IEnumerable<T> Tree<T>(DependencyObject root) where T:DependencyObject
    {if(root is T match)yield return match;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Tree<T>(System.Windows.Media.VisualTreeHelper.GetChild(root,i)))yield return child;}
    [STAThread] static int Main(string[] args)
    {
        var app=new App{ShutdownMode=ShutdownMode.OnExplicitShutdown};app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Tunnelito;component/Theme.xaml")});SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        MainWindow? window=null;
        try
        {
            foreach(string mode in new[]{"orbit","classic"})
            {
                string folder=Path.Combine(Path.GetTempPath(),"Tunnelito-feature-QA-"+Guid.NewGuid().ToString("N"));Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR",folder);Environment.SetEnvironmentVariable("TUNNELITO_INLINE_OVERLAY","1");
                var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);listener.Start();int port=((System.Net.IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
                var store=new Store(folder);var profile=new Profile{Name="Test only",LocalPort=port,ProxyUri="http://127.0.0.1:"+port,Config=$"{{\"inbounds\":[{{\"type\":\"mixed\",\"listen\":\"127.0.0.1\",\"listen_port\":{port}}}],\"outbounds\":[{{\"type\":\"selector\",\"tag\":\"proxy\",\"outbounds\":[\"direct\"]}},{{\"type\":\"direct\",\"tag\":\"direct\"}}]}}"};store.Profiles.Add(profile);store.Settings.LastConnectedProfileId=profile.Id;store.Settings.Connection=new(false,false,port);store.Settings.SharedQuickRoutes=[];store.Settings.UiMode=mode;store.Settings.TrayEnabled=false;store.Settings.QuietMode=false;store.Settings.CheckComponentUpdates=false;store.Settings.InterfaceMotion=false;store.Settings.AsciiBackground=false;store.Save();
                window=new MainWindow();window.Show();Pump();Check(!((TextBlock)window.FindName("Notice")).Text.Contains("Профили и настройки хранятся на этом компьютере"),mode+" footer has no default informational caption");var backend=(Workspace)typeof(MainWindow).GetField("backend",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
                if (args.Contains("--certificate-reinstall"))
                {
                    Call(window, "InitializeHttpsSettings");
                    var panel = (StackPanel)((StackPanel)window.FindName("SettingsPage")).Children[^1];
                    var buttons = ((WrapPanel)panel.Children[^1]).Children.OfType<Button>().ToArray();
                    try
                    {
                        for (int attempt = 0; attempt < 2; attempt++)
                        {
                            var confirmTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                            confirmTimer.Tick += (_, _) =>
                            {
                                var dialog = app.Windows.OfType<ThemedWindow>().FirstOrDefault(w=>w.Title=="Сертификат Tunnelito");
                                if (dialog == null) return;
                                confirmTimer.Stop();
                                Tree<Button>(dialog).Single(b=>Equals(b.Content,"Добавить в доверенные")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            };
                            confirmTimer.Start();
                            try { buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                            finally { confirmTimer.Stop(); }
                            for (int retry = 0; retry < 400 && !buttons[0].IsEnabled && !buttons[1].IsEnabled; retry++) { ConfirmTestRootPrompt(); Pump(25); }
                            Check(HttpsCertificate.Trusted(folder) && buttons[1].IsEnabled, "Certificate installed through button");
                            buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            for (int retry = 0; retry < 400 && !buttons[0].IsEnabled && !buttons[1].IsEnabled; retry++) { ConfirmTestRootPrompt(); Pump(25); }
                            Check(!HttpsCertificate.Trusted(folder) && buttons[0].IsEnabled, "Certificate removed through button");
                        }
                    }
                    finally { HttpsCertificate.Remove(folder); }
                    window.Close();
                    return 0;
                }
                var session=backend.ModernSession;
                var proxyProperty=session.GetType().GetProperty("Proxy")!;
                var activeProperty=session.GetType().GetProperty("ActiveProfile")!;
                using var process=System.Diagnostics.Process.GetCurrentProcess();
                var testProfile=new Profile {Core="Xray",Name="Connection fixture"};
                File.WriteAllText(Path.Combine(folder,testProfile.Id+".runtime.json"),"{}");
                try
                {
                    activeProperty.SetValue(session,testProfile);
                    proxyProperty.SetValue(session,process);
                    session.XrayConnections.Record("accepted tcp:preview.example:443 [in -> proxy]");
                    Call(backend,"ConnectionSessionChanged");
                    for(int i=0;i<60 && backend.ModernConnections.Count==0;i++) Pump(25);
                    Check(!backend.ModernConnectionsVisible && backend.ModernConnections.Count==1,mode+" prefetch before navigation");
                    Call(window,"SelectPage",4);
                    Check(((Panel)window.FindName("ConnectionRows")).Children.Count==1,mode+" first render without timer tick");
                }
                finally
                {
                    proxyProperty.SetValue(session,null);
                    activeProperty.SetValue(session,null);
                    session.XrayConnections.Clear();
                }
                Check(backend.ModernConnections.Count==0,mode+" discard stopped session");
                Call(window,"SelectPage",0);
                Call(backend,"ConnectionSessionChanged");
                var advanced=(ComboBox)window.FindName("AdvancedSection");
                Check(advanced.Items.Count==(BuildEdition.Developer?7:2),mode+" edition limits advanced sections");
                Check(advanced.Items.Cast<string>().Contains("JSON / YAML")==BuildEdition.Developer,mode+" raw editor follows edition");
                var deletionStore = backend.ModernStore;
                var source = new SubscriptionSource { Group = "Delete fixture" };
                var singleDelete = new Profile { Name = "Delete one", SubscriptionId = source.Id };
                var groupDelete = new Profile { Name = "Delete group", SubscriptionId = source.Id };
                deletionStore.Settings.Subscriptions.Add(source);
                deletionStore.Profiles.AddRange([singleDelete, groupDelete]);
                Call(backend, "RemoveSavedServerCore", singleDelete, null!, (Func<string,bool>)(_ => false));
                Check(deletionStore.Profiles.Contains(singleDelete), mode + " cancelled removal preserves server");
                Call(backend, "RemoveSavedServerCore", singleDelete, null!, (Func<string,bool>)(_ => true));
                Check(!new Store(folder).Profiles.Any(p=>p.Id==singleDelete.Id) && deletionStore.Profiles.Contains(groupDelete),
                    mode + " individual server removed from disk");
                Call(backend, "RemoveSavedServerCore", null!, source, (Func<string,bool>)(_ => true));
                var afterRemoval = new Store(folder);
                Check(!afterRemoval.Settings.Subscriptions.Any(s=>s.Id==source.Id) && !afterRemoval.Profiles.Any(p=>p.SubscriptionId==source.Id)
                    && afterRemoval.Profiles.Any(p=>p.Id==profile.Id), mode + " subscription and its servers removed from disk");
                Check(!backend.ModernStore.Settings.KillSwitchEnabled&&window.FindName("KillSwitchToggle") is CheckBox {IsChecked:false},mode+" kill switch control is available and disabled by default");
                Check(window.FindName("KillSwitchRelease") is Button,mode+" kill switch has an explicit recovery action");
                if(mode=="orbit")
                {
                    Check(((Border)window.FindName("NormalFooter")).ActualHeight==0,"No empty bottom strip");
                    var serverActions=(Button)window.FindName("ServerActions");
                    serverActions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump();
                    var actions=((StackPanel)window.FindName("ServerActionList")).Children.OfType<Button>().Where(b=>b.IsVisible).ToArray();
                    Check(actions.Length==7 && actions.Any(b=>System.Windows.Automation.AutomationProperties.GetName(b).Contains("автообновление подписок",StringComparison.OrdinalIgnoreCase)),
                        "Server actions menu includes the subscription refresh toggle");
                    serverActions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump();
                    var navigation=(StackPanel)window.FindName("Navigation");
                    var navigationBlock=(StackPanel)navigation.Parent;
                    Check(Grid.GetRow(navigationBlock)==1&&navigationBlock.Children.OfType<Button>().Any(b=>b.Content?.ToString()=="Настройки")&&navigationBlock.Children.OfType<Button>().Any(b=>b.Name=="VersionButton"),"All sidebar navigation and settings share one bottom block");
                    Call(window,"ShowOrbitSettings",true);Pump();
                    var categories=(StackPanel)window.FindName("SettingsCategories");var categoryPage=(StackPanel)window.FindName("SettingsCategoryPage");
                    Check(categories.Children.Count>=8,"Settings uses task categories instead of an expanded control list");
                    var close=(Button)window.FindName("SettingsClose");var back=(Button)window.FindName("SettingsCategoryBack");
                    Check(close.Width>=44&&close.Height>=44&&close.ToolTip?.ToString()=="Закрыть настройки","Settings close has a labeled 44 pixel target");
                    Check(back.MinHeight>=44&&back.Content is Grid,"Settings back is a bordered button with an arrow");
                    Check(!((FrameworkElement)window.FindName("OrbitBackdrop")).IsVisible,"Settings hide Orbit backdrop");
                    int captureIndex=0;
                    foreach(var category in categories.Children.OfType<Button>())
                    {
                        Check(category.IsVisible,"Settings category is visible before clicking");
                        var title=Tree<TextBlock>(category).First().Text;
                        category.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump(15);
                        if (title is "Подключение" or "DNS и профиль" or "Диагностика" or "Обновления")
                        {
                            bool connection=title=="Подключение";
                            var target=(FrameworkElement)window.FindName(connection?"OrbitConnectionPage":"AdvancedHost");
                            var returnButton=(Button)window.FindName(connection?"ConnectionBack":"AdvancedBack");
                            Check(target.IsVisible && returnButton.IsVisible && returnButton.Content.ToString()=="Назад к настройкам",
                                "Direct settings page: "+title);
                            returnButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Pump();
                            Check(categories.IsVisible && !target.IsVisible,"Return from "+title);
                            continue;
                        }
                        Check(categoryPage.Children.Cast<UIElement>().Count(x=>x.Visibility==Visibility.Visible)==1,"A settings category shows exactly one page");
                        if(args.Contains("--settings-capture"))
                        {
                            foreach(var size in new[]{(1380d,900d),(1000d,680d)})
                            {
                                window.Width=size.Item1;window.Height=size.Item2;Pump(80);window.UpdateLayout();
                                var scroll=(ScrollViewer)window.FindName("SettingsScroll");scroll.ScrollToEnd();Pump(40);
                                var drawer=(Border)window.FindName("OrbitSettingsDrawer");
                                Check(back.TransformToAncestor(drawer).Transform(new Point(0,0)).Y<180,"Back remains above scrollable content");
                                foreach(var input in Tree<CheckBox>(categoryPage).Where(c=>c.IsVisible))
                                    Check(input.DesiredSize.Width<=input.ActualWidth+1,"Setting toggle fits available width");
                                void SaveDrawer(string suffix)
                                {
                                    string target=Path.Combine(Path.GetTempPath(),"Tunnelito-settings-layout");Directory.CreateDirectory(target);
                                    var captured=new System.Windows.Media.Imaging.RenderTargetBitmap((int)drawer.ActualWidth,(int)drawer.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
                                    var visual=new System.Windows.Media.DrawingVisual();using(var dc=visual.RenderOpen())dc.DrawRectangle(new System.Windows.Media.VisualBrush(drawer){Stretch=System.Windows.Media.Stretch.None},null,new Rect(0,0,drawer.ActualWidth,drawer.ActualHeight));captured.Render(visual);
                                    var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(captured));using var stream=File.Create(Path.Combine(target,$"category-{captureIndex}-{(int)size.Item2}-{suffix}.png"));encoder.Save(stream);
                                }
                                SaveDrawer("bottom");
                                scroll.ScrollToTop();Pump(40);
                                string path=Path.Combine(Path.GetTempPath(),"Tunnelito-settings-layout");Directory.CreateDirectory(path);
                                var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)drawer.ActualWidth,(int)drawer.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);var drawing=new System.Windows.Media.DrawingVisual();using(var dc=drawing.RenderOpen())dc.DrawRectangle(new System.Windows.Media.VisualBrush(drawer){Stretch=System.Windows.Media.Stretch.None},null,new Rect(0,0,drawer.ActualWidth,drawer.ActualHeight));image.Render(drawing);
                                var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));using var file=File.Create(Path.Combine(path,$"category-{captureIndex}-{(int)size.Item2}.png"));png.Save(file);
                            }
                            captureIndex++;
                        }
                        ((Button)window.FindName("SettingsCategoryBack")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    Check(((TextBlock)window.FindName("MaterialLabel")).Visibility==Visibility.Collapsed,"Background caption remains hidden");
                    Call(window,"ShowOrbitSettings",false);
                }
                var slow=new Profile{Name="Slow QA",Core="sing-box",Config=profile.Config};var fast=new Profile{Name="Fast QA",Core="sing-box",Config=profile.Config};
                backend.ModernStore.Profiles.Add(slow);backend.ModernStore.Profiles.Add(fast);
                Call(window,"RecordLatency",new ServerLatency(slow.Name,slow.Core,"qa","1076 мс",1076){ProfileId=slow.Id});
                Call(window,"RecordLatency",new ServerLatency(fast.Name,fast.Core,"qa","50 мс",50){ProfileId=fast.Id});
                Call(window,"RefreshProfiles");var rows=(StackPanel)window.FindName("ProfileRows");
                Check(Tree<TextBlock>(rows).Where(t=>t.Text is "Fast QA" or "Slow QA").Select(t=>t.Text).SequenceEqual(new[]{"Fast QA","Slow QA"}),mode+" profile list sorts by measured delay");
                var single=new Profile{Name="Single QA",Core="sing-box",Config="{}"};
                backend.ModernStore.Profiles.Add(single);
                Call(window,"SelectPage",1);
                Pump();
                var ping=Tree<Button>(rows).Single(b=>b.Tag?.ToString()==single.Id && b.Content?.ToString()=="Пинг");
                Check(ping.IsVisible && ping.IsEnabled,mode+" single probe button available");
                ping.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for(int tick=0;tick<60 && ConnectionSnapshots.Get(backend.ModernStore,single)==null;tick++) Pump(25);
                Pump();
                Check(ConnectionSnapshots.Get(backend.ModernStore,single)!=null &&
                    ConnectionSnapshots.Get(backend.ModernStore,fast)==null && ConnectionSnapshots.Get(backend.ModernStore,slow)==null &&
                    backend.ModernProfile?.Id==profile.Id,mode+" single probe only updates requested server without switching");
                Check(Tree<Button>(rows).Any(b=>b.Tag?.ToString()==single.Id && b.IsEnabled && b.Content?.ToString()=="Пинг"),mode+" single probe returns to idle");
                backend.ModernStore.Profiles.Remove(single);
                Call(window,"SelectPage",0);
                if(mode=="orbit")
                {
                    var tree=(StackPanel)window.FindName("OrbitServerTree");
                    var search=(TextBox)window.FindName("OrbitServerSearch");
                    var groupA=new Profile{Name="Probe A",SubscriptionGroup="Lab",Core="sing-box",Config="{}"};
                    var groupB=new Profile{Name="Probe B",SubscriptionGroup="Lab",Core="sing-box",Config="{}"};
                    backend.ModernStore.Profiles.Add(groupA);
                    backend.ModernStore.Profiles.Add(groupB);
                    search.Text="Probe A";
                    var targets=(Profile[])Call(window,"GroupTargets","Lab")!;
                    Check(targets.Select(p=>p.Id).ToHashSet().SetEquals(new[]{groupA.Id,groupB.Id}),"Group ping includes filtered members and excludes other groups");
                    var box=(StackPanel)tree.Children[0];
                    var strip=(DockPanel)box.Children[0];
                    ((Button)strip.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(box.Children[1].Visibility==Visibility.Collapsed && ConnectionSnapshots.Get(backend.ModernStore,groupA)==null,"Arrow collapses without probing");
                    ((Button)strip.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump();
                    Check(box.Children[1].Visibility==Visibility.Visible && ConnectionSnapshots.Get(backend.ModernStore,groupA)==null,"Left click only expands");
                    var groupMenu=((Button)strip.Children[1]).ContextMenu!;
                    var action=(MenuItem)groupMenu.Items[0];
                    Check(action.Header.ToString()=="Пинг группы","Group context menu");
                    action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Pump();
                    Check(ConnectionSnapshots.Get(backend.ModernStore,groupA)!=null && ConnectionSnapshots.Get(backend.ModernStore,groupB)!=null && ConnectionSnapshots.Get(backend.ModernStore,fast)==null,"Context ping checks only group servers");
                    backend.ModernStore.Profiles.Remove(groupA);
                    backend.ModernStore.Profiles.Remove(groupB);
                    search.Clear();
                    Call(window,"RefreshOrbitTree");
                    Check(Tree<Button>(tree).Where(b=>b.Tag?.ToString()==fast.Id||b.Tag?.ToString()==slow.Id).Select(b=>b.Tag?.ToString()).SequenceEqual(new[]{fast.Id,slow.Id}),"Orbit sidebar uses the same numeric delay order");
                }
                Check(backend.ModernProfile?.Id==profile.Id,mode+" latency sorting preserves the selected profile");
                var versionButton=(Button)window.FindName("VersionButton");
                Check(Tree<TextBlock>(versionButton).Any(t=>t.Text=="О программе") && Tree<TextBlock>(versionButton).Any(t=>t.Text==AppUpdates.CurrentVersion),mode+" unified sidebar entry");
                versionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                var about=(Grid)window.FindName("ChangesOverlay");
                var switchPage=(Button)window.FindName("AboutSwitch");
                var releases=(StackPanel)window.FindName("ReleaseHistory");
                Check(about.IsVisible && releases.IsVisible && !((Button)window.FindName("AboutUpdates")).IsVisible &&
                    Tree<TextBlock>(releases).First().Text==AppUpdates.CurrentVersion && Tree<TextBlock>(releases).Any(t=>t.Text=="1.0.0") && Tree<TextBlock>(releases).Any(t=>t.Text=="1.1.0"),mode+" version history first");
                switchPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                Check(!releases.IsVisible && ((Button)window.FindName("AboutUpdates")).IsVisible &&
                    Tree<Button>(about).Any(b=>b.Content?.ToString()=="Открыть папку данных"),mode+" About shows changes and data-folder action");
                Check(Tree<TextBlock>(about).Any(t=>t.Text.Contains("Discord HTTPS")&&t.Text.Contains("Telegram Web")&&t.Text.Contains("Steam API")),mode+" About explains service checks");
                ((Button)window.FindName("AboutUpdates")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                Check(!about.IsVisible && ((FrameworkElement)window.FindName("AdvancedHost")).IsVisible,mode+" About opens updates");
                Call(window,"SelectPage",0);
                var filter=(ComboBox)window.FindName("ProfileCoreFilter");
                filter.SelectedIndex=2;Call(window,"RefreshProfiles");
                Check(!Tree<TextBlock>(rows).Any(t=>t.Text is "Fast QA" or "Slow QA"),mode+" Xray filter hides sing-box profiles");
                filter.SelectedIndex=1;Call(window,"RefreshProfiles");
                Check(Tree<TextBlock>(rows).Any(t=>t.Text=="Fast QA"),mode+" sing-box filter includes sing-box profiles");
                filter.SelectedIndex=0;
                Call(window,"SnapshotButtonState",true,false);var probe=(Button)window.FindName("ProfileProbeButton");
                Check(((System.Windows.Media.SolidColorBrush)probe.Background).Color==System.Windows.Media.Color.FromRgb(115,58,58)&&probe.Content.ToString()=="Отменить проверку",mode+" running probe is red and offers cancellation");
                Call(window,"SnapshotButtonState",false,true);
                Check(((System.Windows.Media.SolidColorBrush)probe.Background).Color==System.Windows.Media.Color.FromRgb(40,82,59)&&probe.Content.ToString()=="Проверка завершена",mode+" completed probe is green and labelled as finished");
                if(Environment.GetEnvironmentVariable("TUNNELITO_QA_CAPTURE") is {Length:>0} capture)
                {
                    Call(window,"SelectPage",1);Pump();Directory.CreateDirectory(capture);
                    var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);bitmap.Render(window);
                    var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using(var file=File.Create(Path.Combine(capture,mode+"-snapshot.png")))encoder.Save(file);
                    Call(window,"SelectPage",0);
                }
                Call(window,"SnapshotButtonState",false,false);
                backend.ModernStore.Profiles.Remove(slow);backend.ModernStore.Profiles.Remove(fast);Call(window,"RefreshProfiles");
                using(var importDialog=new DisposableSubscriptionDialog(window))
                {
                    Check(importDialog.Accepted&&importDialog.Window.ProfilePreview?.Profile.Protocol=="VLESS"&&importDialog.Window.Source==null,mode+" subscription dialog routes a VLESS link into profile preview");
                }
                Call(window,"SelectPage",2);Pump();Check(Tree<Button>(window).Any(b=>b.Content?.ToString()=="Домены из буфера…"),mode+" offers bulk domain insertion");
                bool seen=false;var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                timer.Tick+=(_,_)=>{var dialog=app.Windows.OfType<DomainBatchWindow>().FirstOrDefault();if(dialog==null)return;timer.Stop();seen=dialog.Owner==window;Tree<Button>(dialog).Single(b=>b.Content?.ToString()=="Добавить выбранные").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
                timer.Start();try{Call(window,"OpenDomainBatch",string.Join('\n',Enumerable.Range(0,1000).Select(i=>"bulk"+i+".example.org")));}finally{timer.Stop();}Pump();
                Check(seen&&backend.ModernStore.Settings.SharedQuickRoutes!.Count==1000,mode+" bulk preview saves one thousand domains: "+((TextBlock)window.FindName("Notice")).Text);
                Check(((StackPanel)window.FindName("AppRoutes")).Children.Count==100,mode+" large library renders one page");
                Check(new Store(folder).Settings.SharedQuickRoutes!.Count==1000,mode+" domain rules survive reload");
                Check(Tree<Button>(window).Any(b=>b.Content?.ToString()=="Экспорт доменов…"),mode+" offers export");
                foreach(bool asJson in new[]{true,false})
                {
                    string domain=asJson?"json-import.example.org":"text-import.example.org";
                    string exported=DomainRuleTransfer.Export([new("domain_suffix",domain,"Через VPN")],asJson);
                    string file=Path.Combine(folder,asJson?"export.json":"export.txt");File.WriteAllText(file,exported);
                    AcceptRules(app,window,()=>backend.ModernImportText(File.ReadAllText(file)));
                    Check(backend.ModernStore.Settings.SharedQuickRoutes!.Any(r=>r.Value==domain)&&backend.ModernStore.Profiles.Count==1,mode+" ordinary file import recognizes exported "+(asJson?"JSON":"TXT"));
                }
                string updateExport=DomainRuleTransfer.Export([new("domain_suffix","json-import.example.org","Напрямую")],true);int beforeUpdate=backend.ModernStore.Settings.SharedQuickRoutes!.Count;
                AcceptRules(app,window,()=>backend.ModernImportText(updateExport));
                Check(backend.ModernStore.Settings.SharedQuickRoutes!.Count==beforeUpdate&&backend.ModernStore.Settings.SharedQuickRoutes.Single(r=>r.Value=="json-import.example.org").Direct,mode+" reimport updates changed route without duplicate");
                var same=new DomainBatchWindow(updateExport,backend.ModernStore.Settings.SharedQuickRoutes.Select(r=>new RouteRule{Kind=r.Kind,Value=r.Value,Route=r.Direct?"Напрямую":r.Zapret?"Через zapret":"Через VPN"}));same.Show();Pump();Check(Tree<TextBlock>(same).Any(t=>t.Text.Contains("Импорт не требуется")),mode+" identical export explains that rules already match");same.Close();
                Call(window,"SelectPage",3);
                Pump();
                var labels = Tree<Button>(window).Select(b => b.Content?.ToString()).ToHashSet();
                var repairLabel = BuildEdition.Developer ? "Переустановить ядра Tunnelito…" : "Восстановить компоненты…";
                Check(labels.Contains(repairLabel),mode+" offers scoped core repair");
                Check(labels.Contains("Применить HTTPS-настройки")==BuildEdition.Developer &&
                    !backend.ModernStore.Settings.UseHttpsInspection,mode+" HTTPS controls follow edition and default off");
                Check(labels.Contains("Удалить доверие")==BuildEdition.Developer &&
                    labels.Contains("Очистить временные правила")==BuildEdition.Developer,mode+" inspection tools follow edition");
                bool noTrustBlocked=false;
                try { Wait(backend.ModernSetHttpsInspection(true,[])); }
                catch(NotSupportedException) when (!BuildEdition.Developer) { noTrustBlocked=true; }
                catch(InvalidOperationException) when (BuildEdition.Developer) { noTrustBlocked=true; }
                Check(noTrustBlocked&&!backend.ModernStore.Settings.HttpsInspection,mode+" untrusted inspection cannot be enabled accidentally");
                if(mode=="orbit"&&args.Contains("--process"))
                {
                    backend.ModernSaveRoutes([]);BundledCores.Bind(backend.ModernStore,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Tunnelito"));
                    Wait(backend.ModernSession.Connect(backend.ModernProfile!,false));
                    Check(JsonTools.Object(backend.ModernSession.ActiveRuntimeConfig)["route"]!["find_process"]!.GetValue<bool>(),"Live sing-box config enables lookup with zero application rules");
                    var target=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);target.Start();int targetPort=((System.Net.IPEndPoint)target.LocalEndpoint).Port;
                    using var handler=new System.Net.Http.HttpClientHandler{Proxy=new System.Net.WebProxy("http://127.0.0.1:"+port),UseProxy=true};using var client=new System.Net.Http.HttpClient(handler){Timeout=TimeSpan.FromSeconds(12)};using var cancel=new CancellationTokenSource();
                    var accepted=target.AcceptTcpClientAsync();var request=client.GetAsync("http://127.0.0.1:"+targetPort+"/",cancel.Token);Wait(accepted);using var upstream=accepted.Result;
                    using var monitor=new ConnectionMonitor();List<ConnectionRow> observed=[];
                    var deadline=DateTime.UtcNow.AddSeconds(5);
                    do{var read=monitor.Read(backend.ModernSession.ActiveRuntimeConfig,false,[],CancellationToken.None);Wait(read);observed=read.Result;Pump(100);}while(!observed.Any(r=>r.ProcessPath.Length>0)&&DateTime.UtcNow<deadline);
                    Check(observed.Any(r=>r.ProcessPath.EndsWith("FeatureChecks.exe",StringComparison.OrdinalIgnoreCase)),"Actual sing-box API identifies the test application without EXE routing rules");
                    cancel.Cancel();try{Wait(request);}catch(OperationCanceledException){}target.Stop();Wait(backend.ModernSession.StopAll());
                }
                if(mode=="orbit"&&(args.Contains("--repair")||args.Contains("--validate")))
                {
                    Check(backend.ModernStore.Settings.SharedQuickRoutes!.Any(r=>r.Outbound=="@proxy"),"Repair fixture retains normalized common routes");
                    backend.ModernStore.Profiles.Add(new Profile{Core="Xray",Name="Xray validation fixture",QuickRoutes=backend.ModernStore.Settings.SharedQuickRoutes.ToList(),Config="{\"outbounds\":[{\"protocol\":\"socks\",\"tag\":\"proxy\",\"settings\":{\"servers\":[{\"address\":\"127.0.0.1\",\"port\":9}]}}]}"});backend.ModernStore.Save();
                    string installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Tunnelito");BundledCores.Bind(backend.ModernStore,installed);
                    if(args.Contains("--validate"))
                    {
                        Wait((Task)Call(backend,"ValidateNewSingBox",backend.ModernStore.Settings.Engines["sing-box"],CancellationToken.None)!);
                        Wait((Task)Call(backend,"ValidateNewProxyCore","Xray",backend.ModernStore.Settings.Engines["Xray"],CancellationToken.None)!);
                        Check(true,"Sing-box and Xray validators accept normalized @proxy rules after runtime resolution");
                        backend.ModernStore.Profiles.Add(new Profile{Name="Unfinished profile",Config="{\"outbounds\":[{\"type\":\"direct\"}]}"});
                        backend.ModernStore.Settings.RoutingPreset="proxy";backend.ModernStore.Settings.FallbackRoute="proxy";
                        bool reproduced=false;try{_=RuntimePolicy.Config(backend.ModernStore.Profiles.Last(),backend.ModernStore.Settings,ConnectionMode.VpnOnly);}catch(InvalidOperationException ex){reproduced=ex.Message.Contains("нет выхода VPN");}
                        Check(reproduced,"Reproduces missing VPN output in unfinished dormant profile");
                        foreach(string core in new[]{"sing-box","Xray","mihomo"})
                        {
                            Wait((Task)Call(backend,"CheckRepairProxy",core,backend.ModernStore.Settings.Engines[core],null!)!);
                            Check(true,core+" repair self-test ignores unfinished profiles and user proxy preset");
                        }
                        window.Close();window=null;Pump();continue;
                    }
                    Wait(backend.ModernSession.Connect(backend.ModernProfile!,false));int beforePid=backend.ModernSession.Proxy!.Id;
                    backend.ModernStore.Profiles.Add(new Profile{Name="Unfinished profile",Config="{\"outbounds\":[{\"type\":\"direct\"}]}"});backend.ModernStore.Settings.RoutingPreset="proxy";backend.ModernStore.Save();
                    var originalProfiles=File.ReadAllText(Path.Combine(folder,"profiles.json"));
                    Wait(backend.ModernRepairCores(Console.WriteLine));
                    Check(backend.ModernSession.ProxyRunning&&backend.ModernSession.Proxy!.Id!=beforePid,"Repair resumes only its own local test core after replacement");
                    Check(File.ReadAllText(Path.Combine(folder,"profiles.json"))==originalProfiles,"Core repair preserves profiles byte-for-byte");
                    Check(backend.ModernStore.Settings.ComponentInstalls.Count==4&&backend.ModernStore.Settings.ComponentInstalls.Values.All(r=>r.Executable.StartsWith(folder,StringComparison.OrdinalIgnoreCase)),"Four downloaded pinned cores are bound to the isolated store");
                    Check(!backend.ModernStore.Settings.Connection!.Tun&&!backend.ModernStore.Settings.Connection.SystemProxy,"Repair preserves local-only test transport");
                    Wait(backend.ModernSession.StopAll());
                }
                window.Close();window=null;Pump();
            }
            Console.WriteLine($"COMPLETE: {count} feature checks passed.");return 0;
        }
        catch(Exception ex){Console.WriteLine(ex);return 1;}
        finally{window?.Close();app.Shutdown();}
    }
}

sealed class DisposableSubscriptionDialog:IDisposable
{
    public SubscriptionWindow Window{get;}
    public bool Accepted{get;}
    public DisposableSubscriptionDialog(Window owner)
    {
        Window=new SubscriptionWindow([],"vless://11111111-1111-4111-8111-111111111111@node.example.invalid:8446?security=none&fp=chrome&type=ws&path=%2Fvless&packetEncoding=xudp&encryption=none#QA","QA"){Owner=owner};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=(_,_)=>{timer.Stop();var button=Find<Button>(Window).Single(b=>b.Content?.ToString()=="Загрузить предпросмотр");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
        timer.Start();try{Accepted=Window.ShowDialog()==true;}finally{timer.Stop();}
    }
    static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T item)yield return item;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Find<T>(System.Windows.Media.VisualTreeHelper.GetChild(root,i)))yield return child;}
    public void Dispose(){if(Window.IsVisible)Window.Close();}
}
