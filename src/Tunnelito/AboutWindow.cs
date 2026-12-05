using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tunnelito;

public sealed class AboutWindow : ThemedWindow
{
    public AboutWindow(string dataFolder)
    {
        Title="О Tunnelito";Width=570;Height=Math.Min(700,SystemParameters.WorkArea.Height-80);MinWidth=440;MinHeight=Math.Min(420,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ShowInTaskbar=false;ResizeMode=ResizeMode.CanResize;
        var root=new DockPanel{Margin=new Thickness(28)};Content=root;
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,20,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var close=new Button{Content="Закрыть",IsCancel=true,IsDefault=true,MinWidth=100};close.Click+=(_,_)=>Close();footer.Children.Add(close);
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};root.Children.Add(scroll);
        var body=new StackPanel();scroll.Content=body;
        var heading=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,8)};
        heading.Children.Add(new RouteMark{Width=34,Height=34,Margin=new Thickness(0,0,12,0),Motion=false});
        heading.Children.Add(new TextBlock{Text="Tunnelito",FontSize=28,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});body.Children.Add(heading);
        var version=new TextBlock{Text="Версия "+AppUpdates.CurrentVersion,FontSize=13,Margin=new Thickness(0,0,0,22)};version.SetResourceReference(TextBlock.ForegroundProperty,"Muted");body.Children.Add(version);
        Add("Подключение","VPN и zapret включаются отдельно. Запуск ядра ещё не подтверждает доступ к интернету — проверь подключение по HTTPS.");
        Add("Профили и правила","Правила общие для всех профилей и групп. Применение правил переподключает работающий VPN. Правила приложений требуют sing-box с TUN.");
        Add("Проверка серверов","Проверка показывает доступ к контрольным сайтам, Discord HTTPS, Telegram Web и Steam API через выбранный сервер. Она не проверяет голос Discord, вход в аккаунты или скорость загрузки игр.");
        Add("Настройки","Здесь доступны подключение и DNS, JSON/YAML, подписки, диагностика и запуск вместе с Windows.");
        var divider=new Border{BorderThickness=new Thickness(0,1,0,0),Margin=new Thickness(0,8,0,16)};divider.SetResourceReference(Border.BorderBrushProperty,"Line");body.Children.Add(divider);
        body.Children.Add(new TextBlock{Text="Данные на этом компьютере",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)});
        var path=new TextBlock{Text=dataFolder,TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,0,0,12)};path.SetResourceReference(TextBlock.ForegroundProperty,"Muted");body.Children.Add(path);
        var open=new Button{Content="Открыть папку данных",HorizontalAlignment=HorizontalAlignment.Left};body.Children.Add(open);
        var error=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};error.SetResourceReference(TextBlock.ForegroundProperty,"Muted");body.Children.Add(error);
        open.Click+=(_,_)=>
        {
            try{if(!Directory.Exists(dataFolder))throw new DirectoryNotFoundException();Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=true,ArgumentList={Path.GetFullPath(dataFolder)}});}
            catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException){error.Text="Не удалось открыть папку. Путь указан выше.";}
        };
        void Add(string title,string text)
        {
            body.Children.Add(new TextBlock{Text=title,FontSize=14,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)});
            var copy=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=13,Margin=new Thickness(0,0,0,18),LineHeight=20};copy.SetResourceReference(TextBlock.ForegroundProperty,"Muted");body.Children.Add(copy);
        }
    }
}
