using System.Windows;
using System.Windows.Controls;

namespace Tunnelito;

public partial class MainWindow
{
    void LoadSharedConnection()
    {
        var common=backend.ModernStore.Settings.Connection;
        if(common==null)return;
        SharedTun.IsChecked=common.Tun;SharedSystemProxy.IsChecked=common.SystemProxy;SharedPort.Text=common.LocalPort.ToString();
    }
    void SaveSharedConnection(object sender,RoutedEventArgs e)
    {
        try{backend.ModernSaveConnection(SharedTun.IsChecked==true,SharedSystemProxy.IsChecked==true,JsonTools.Port(SharedPort.Text.Trim()));RefreshFromBackend();SharedConnectionMessage.Text="Общий режим сохранён для всех профилей. Для работающего VPN нажми «Применить правила».";}
        catch(Exception ex){SharedConnectionMessage.Text=ex.Message;}
    }
    public int UpdatePage=>currentPage;
    public int UpdateSection=>AdvancedHost.Visibility==Visibility.Visible && AdvancedSection.SelectedIndex>=0 ? Array.IndexOf(new[]{1,2,3,4,5,6,8},AdvancedTabs[AdvancedSection.SelectedIndex]) : -1;
    public void RestoreUpdateView(UpdateResume state)
    {
        SelectPage(Math.Clamp(state.Page,0,4));
        int[] persistedTabs=[1,2,3,4,5,6,8];
        if(state.Section>=0&&state.Section<persistedTabs.Length && AdvancedTabs.Contains(persistedTabs[state.Section]))ShowAdvanced(persistedTabs[state.Section]);
        if(state.Draft.TryGetValue("SharedTun",out var tun))SharedTun.IsChecked=bool.Parse(tun);
        if(state.Draft.TryGetValue("SharedSystemProxy",out var proxy))SharedSystemProxy.IsChecked=bool.Parse(proxy);
        if(state.Draft.TryGetValue("SharedPort",out var port))SharedPort.Text=port;
        if(state.Hidden&&backend.ModernStore.Settings.TrayEnabled)HideToTray();
        else if(state.Minimized)WindowState=WindowState.Minimized;
        RefreshFromBackend();
    }
    void EnableSubscriptionTraffic(object sender,RoutedEventArgs e)
    {
        try{backend.ModernEnableSubscriptionTraffic();RefreshFromBackend();Toast("Системный прокси настроен для выбранного сервера. Включи VPN, затем проверь HTTPS.");}
        catch(Exception ex){Toast(ex.Message);}
    }
    bool settingUpZapret;
    void CancelSetupClick(object sender,RoutedEventArgs e)
    {
        ZapretCancelButton.IsEnabled=false;
        ZapretSetupStatus.Text="Отменяю проверку…";
        backend.CancelZapretSetup();
    }
    async void SetupZapretClick(object sender,RoutedEventArgs e)
    {
        if(settingUpZapret)return;
        settingUpZapret=true;
        ZapretSetupButton.IsEnabled=ZapretManual.IsEnabled=false;
        ZapretManual.IsExpanded=false;
        ZapretCancelButton.IsEnabled=true;
        ZapretCancelButton.Visibility=ZapretSetupStatus.Visibility=Visibility.Visible;
        ZapretSetupStatus.Text="Готовлю проверку…";
        try
        {
            var result=await backend.ModernSetupZapret(text=>{
                ZapretSetupStatus.Text=text;
                if(text.StartsWith("Сохраняю"))ZapretCancelButton.IsEnabled=false;
            });
            RefreshFromBackend();LoadZapretStrategies();
            ZapretSetupStatus.Text=result;Toast(result);
        }
        catch(OperationCanceledException){ZapretSetupStatus.Text="Настройка отменена.";}
        catch(Exception ex){ZapretSetupStatus.Text=ex.Message;}
        finally
        {
            ZapretCancelButton.Visibility=Visibility.Collapsed;
            ZapretSetupButton.IsEnabled=ZapretManual.IsEnabled=true;
            settingUpZapret=false;
        }
    }
    void LoadZapretStrategies()
    {
        try
        {
            var p=backend.ModernStore.Settings;
            bool vpn=backend.ModernSession.ProxyRunning;
            bool discord=p.ConditionalRouting?vpn:p.ZapretDiscordOnly;
            ZapretSetupHint.Text="Проверим напрямую доступ к "+(discord?"Discord":"Discord и YouTube")+", сохраним подходящую стратегию и включим zapret."+
                (vpn&&!backend.ModernSession.ZapretRunning?" VPN может ненадолго переподключиться.":"");
            var strategies=FlowsealStrategies.Resolve(p.ZapretExe,p.StrategyList);
            if(!string.IsNullOrWhiteSpace(p.ZapretArgs)&&!strategies.Any(s=>s.Arguments==p.ZapretArgs))strategies.Insert(0,new Strategy("Текущая сохранённая стратегия",p.ZapretArgs));
            ZapretStrategyChoice.ItemsSource=strategies;
            ZapretStrategyChoice.SelectedItem=strategies.FirstOrDefault(s=>s.Arguments==p.ZapretArgs)??strategies.FirstOrDefault();
        }
        catch(Exception ex){ZapretStrategyMessage.Text=ex.Message;}
    }
    void ReloadZapretStrategies(object sender,RoutedEventArgs e)=>LoadZapretStrategies();
    void SaveZapretStrategy(object sender,RoutedEventArgs e)
    {
        try
        {
            if(ZapretStrategyChoice.SelectedItem is not Strategy strategy)throw new InvalidOperationException("Выбери стратегию из списка.");
            backend.ModernSaveZapretStrategy(strategy);ZapretSetupStatus.Visibility=Visibility.Collapsed;RefreshFromBackend();
            ZapretStrategyMessage.Text="Сохранена: "+strategy.Name+". Автоподбор отключён. Стратегия будет использована при включении zapret.";
        }
        catch(Exception ex){ZapretStrategyMessage.Text=ex.Message;}
    }
    static readonly int[] AdvancedTabs=BuildEdition.Developer ? [1,2,3,4,5,6,8] : [1,6];
    bool syncingSection;
    void SyncModernSection(int tab)
    {
        if(AdvancedHost.Visibility!=Visibility.Visible)return;
        if(tab==0||tab==7){SelectPage(tab==0?0:4);return;}
        if(!AdvancedTabs.Contains(tab)){backend.ModernOpen(1);return;}
        syncingSection=true;try{AdvancedSection.SelectedIndex=Array.IndexOf(AdvancedTabs,tab);}finally{syncingSection=false;}
        Dispatcher.BeginInvoke(()=>{if(AdvancedHost.Visibility==Visibility.Visible)backend.ModernRestyle();});
    }
    void AdvancedSectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!initialized||syncingSection||AdvancedSection.SelectedIndex<0)return;
        backend.ModernOpen(AdvancedTabs[AdvancedSection.SelectedIndex]);backend.ModernRestyle();
    }
    void LoadModernStartup()
    {
        var p=backend.ModernStore.Settings;
        StartupEnabled.IsChecked=p.WindowsStartup;StartupVpn.IsChecked=p.StartupVpn;StartupZapret.IsChecked=p.StartupZapret;
        var profiles=backend.ModernStore.Profiles.Where(p=>p.Core!="zapret").ToArray();
        StartupProfile.ItemsSource=profiles;
        StartupProfile.SelectedItem=profiles.FirstOrDefault(profile=>profile.Id==p.StartupProfileId)??backend.ModernProfile??profiles.FirstOrDefault();
        StartupMessage.Text=backend.StartupStatus.Text;
    }
    void SaveModernStartup(object sender,RoutedEventArgs e)
    {
        try
        {
            backend.ModernSaveStartup(StartupEnabled.IsChecked==true,StartupVpn.IsChecked==true,StartupZapret.IsChecked==true,StartupProfile.SelectedItem as Profile);
            StartupMessage.Text=backend.StartupStatus.Text;Toast("Параметры автозапуска сохранены.");
        }
        catch(Exception ex){StartupMessage.Text=ex.Message;Toast(ex.Message);}
    }
}
