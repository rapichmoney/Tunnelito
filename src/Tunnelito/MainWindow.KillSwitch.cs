using System.Windows;
using System.Windows.Controls;

namespace Tunnelito;
public partial class MainWindow
{
    bool loadingKillSwitch;
    void InitializeKillSwitch()
    {
        var panel=new StackPanel{Margin=new Thickness(0,0,0,16)};
        panel.Children.Add(new TextBlock{Text="Защита при обрыве VPN",FontSize=20,FontWeight=FontWeights.SemiBold});
        panel.Children.Add(new TextBlock{Text="Kill switch",Margin=new Thickness(0,4,0,0)});
        var toggle=new CheckBox{Content="Блокировать интернет при сбое VPN",Margin=new Thickness(0,12,0,8),IsChecked=backend.ModernStore.Settings.KillSwitchEnabled};
        RegisterName("KillSwitchToggle",toggle);
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};
        panel.Children.Add(toggle);panel.Children.Add(new TextBlock{Text="Для sing-box с TUN. При сбое ядра или Tunnelito блокирует самостоятельный выход приложений в интернет. Самому ядру выход разрешён, включая явно заданные прямые маршруты. Обычное выключение VPN снимает блокировку. LAN и другие VPN тоже могут быть недоступны, пока защита активна.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
        var release=new Button{Content="Выключить kill switch и снять блокировку",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,0)};panel.Children.Add(release);panel.Children.Add(status);
        RegisterName("KillSwitchRelease",release);
        void RefreshStatus()
        {
            try
            {
                if(backend.ModernKillSwitchBlocked)status.Text="Интернет вне VPN заблокирован. Подключись снова или сними блокировку этой кнопкой.";
                else status.Text=backend.ModernStore.Settings.KillSwitchEnabled?(backend.ModernKillSwitchArmed?"Защита включена для текущего подключения.":"Настройка включена. Защита начнёт действовать при подключении VPN."):"Выключен.";
            }
            catch(Exception ex){status.Text=ProgramJournal.Clean(ex.Message);}
        }
        async void Change(bool enabled)
        {
            if(loadingKillSwitch)return;
            toggle.IsEnabled=false;release.IsEnabled=false;
            try{await backend.ModernSetKillSwitch(enabled);RefreshStatus();}
            catch(Exception ex){status.Text=ProgramJournal.Clean(ex.Message);}
            finally{loadingKillSwitch=true;toggle.IsChecked=backend.ModernStore.Settings.KillSwitchEnabled;loadingKillSwitch=false;toggle.IsEnabled=true;release.IsEnabled=true;}
        }
        toggle.Checked+=(_,_)=>Change(true);toggle.Unchecked+=(_,_)=>Change(false);release.Click+=(_,_)=>Change(false);
        RefreshStatus();backend.ModernSession.Changed+=()=>Dispatcher.BeginInvoke(RefreshStatus);
        var border=new Border{Style=(Style)FindResource("Panel"),Child=panel,Margin=new Thickness(0,0,0,16)};
        SettingsPage.Children.Insert(0,border);
        if(!legacyUi)InitializeMenuLayout();
    }
}
