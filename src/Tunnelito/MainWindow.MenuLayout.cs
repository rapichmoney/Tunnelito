using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tunnelito;
public partial class MainWindow
{
    void InitializeMenuLayout()
    {
        // Keep the existing controls and handlers; only their containers change.
        var bottom=(StackPanel)Navigation.Parent;
        var dock=(DockPanel)bottom.Parent;
        bottom.Children.Remove(Navigation);
        foreach(var label in bottom.Children.OfType<TextBlock>().ToArray())bottom.Children.Remove(label);
        foreach(var line in bottom.Children.OfType<Border>().ToArray())bottom.Children.Remove(line);
        Navigation.Margin=new Thickness(0);
        bottom.Children.Insert(0,Navigation);
        foreach(var button in Navigation.Children.OfType<Button>())
        {
            button.Height=40;button.Margin=new Thickness(0,2,0,2);
            if(button.Tag?.ToString()=="0")button.Content="Обзор подключения";
            if(button.Tag?.ToString()=="2")button.Content="Маршруты приложений";
            if(button.Tag?.ToString()=="1")button.Content="Подписки и профили";
        }
        bottom.Children.Insert(0,new Border{Height=1,Background=new SolidColorBrush(Color.FromRgb(40,40,40)),Margin=new Thickness(8,12,8,10)});
        OrbitAutoChoice.ToolTip="Выбрать доступный сервер при следующем подключении";
        OrbitAutoChoice.Padding=new Thickness(10,6,10,6);
        foreach(var button in bottom.Children.OfType<Button>())button.Height=36;

        var items=Navigation.Children.OfType<Button>().Concat(bottom.Children.OfType<Button>())
            .Select(b=>(Button:b,b.Height,b.Margin,b.Padding,b.MinHeight)).ToArray();
        var divider=(Border)bottom.Children[0];
        var toolHeader=(Grid)OrbitServerTools.Children[0];
        var headerMargin=toolHeader.Margin;
        var searchLabel=OrbitServerTools.Children.OfType<TextBlock>().First();
        var searchMargin=OrbitServerSearch.Margin;
        var autoMargin=OrbitAutoChoice.Margin;
        bool compact=false;
        OrbitSidebar.SizeChanged+=(_,e)=>
        {
            bool small=e.NewSize.Height<650;
            if(compact==small)return;
            compact=small;
            searchLabel.Visibility=small?Visibility.Collapsed:Visibility.Visible;
            OrbitServerSearch.ToolTip=searchLabel.Text;
            OrbitServerSearch.Margin=small?new Thickness(3,0,3,4):searchMargin;
            OrbitAutoChoice.Margin=small?new Thickness(0):autoMargin;
            OrbitSidebar.Padding=small?new Thickness(14,6,14,4):new Thickness(14,18,14,12);
            divider.Margin=new Thickness(8,small?4:12,8,small?4:10);
            toolHeader.Margin=small?new Thickness(6,0,0,3):headerMargin;
            foreach(var item in items)
            {
                item.Button.MinHeight=small?28:item.MinHeight;
                item.Button.Height=small?30:item.Height;
                item.Button.Padding=small?new Thickness(14,3,14,3):item.Padding;
                item.Button.Margin=small?new Thickness(0):item.Margin;
            }
        };

        var original=SettingsPage.Children.Cast<UIElement>().ToArray();SettingsPage.Children.Clear();
        var protection=original[0];
        var appearance=new StackPanel();var updates=new StackPanel();var sections=new List<(string Name,string Description,UIElement Body)>();
        bool connectionSeen=false;
        foreach(var item in original.Skip(1))
        {
            if(item is Button {Content:"Подключение и DNS"} connection)
            {
                connectionSeen=true;connection.Content="Открыть параметры VPN, zapret и DNS";
                connection.Style=(Style)FindResource(typeof(Button));connection.HorizontalContentAlignment=HorizontalAlignment.Left;
                connection.Padding=new Thickness(14,10,14,10);connection.MinHeight=44;
                var body=new StackPanel();body.Children.Add(new TextBlock{Text="Общий режим для всех серверов",FontSize=21,Margin=new Thickness(0,0,0,12)});
                body.Children.Add(new TextBlock{Text="TUN, системный прокси, DNS и стратегия zapret.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,20)});body.Children.Add(connection);
                sections.Add(("Подключение","VPN, zapret и DNS",body));
            }
            else if(item is StackPanel {Tag:"LegacyCertificate"} legacy)
                sections.Add(("Сертификат Tunnelito","Управление доверием Windows",legacy));
            else if(item is StackPanel https && https.Children.OfType<TextBlock>().Any(t=>t.Text=="Зависимые запросы HTTPS"))
                sections.Add(("HTTPS и сертификаты","Перехват, исключения и доверие",https));
            else if(!connectionSeen)appearance.Children.Add(item);
            else if(item is Expander expander)
            {
                var body=(UIElement)expander.Content;expander.Content=null;
                sections.Add((expander.Header?.ToString()??"Параметры","",body));
            }
            else updates.Children.Add(item);
        }
        sections.Insert(0,("Защита",BuildEdition.Developer?"Kill switch":"Блокировка интернета при сбое VPN",protection));
        sections.Add(("Оформление","Фон, движение и страна",appearance));
        sections.Add(("Обновления",BuildEdition.Developer?"Версия и восстановление ядер":"Версия и восстановление компонентов",updates));
        var categories=new StackPanel();var content=new StackPanel();
        var back=new Button{Content="Назад к настройкам",MinHeight=44,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(14,10,14,10),Margin=new Thickness(0,0,0,16),ToolTip="Вернуться к списку настроек"};
        System.Windows.Automation.AutomationProperties.SetName(back,"Назад к настройкам");
        var backLayout=new Grid();backLayout.ColumnDefinitions.Add(new(){Width=new GridLength(24)});backLayout.ColumnDefinitions.Add(new());
        backLayout.Children.Add(new System.Windows.Shapes.Path{Data=Geometry.Parse("M8,1 L1,8 L8,15 M1,8 L16,8"),Stroke=(Brush)FindResource("Ink"),StrokeThickness=1.5,Width=17,Height=17,VerticalAlignment=VerticalAlignment.Center});
        var backText=new TextBlock{Text="Назад к настройкам",VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(backText,1);backLayout.Children.Add(backText);back.Content=backLayout;
        var pageTitle=new TextBlock{FontSize=24,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,18)};
        var page=new StackPanel();content.Children.Add(page);
        var pageHeader=new StackPanel{Visibility=Visibility.Collapsed};pageHeader.Children.Add(back);pageHeader.Children.Add(pageTitle);
        var settingsDock=(DockPanel)OrbitSettingsDrawer.Child;DockPanel.SetDock(pageHeader,Dock.Top);settingsDock.Children.Insert(1,pageHeader);
        RegisterName("SettingsCategories",categories);RegisterName("SettingsCategoryPage",page);RegisterName("SettingsCategoryBack",back);
        content.Visibility=Visibility.Collapsed;
        back.Click+=(_,_)=>{content.Visibility=Visibility.Collapsed;pageHeader.Visibility=Visibility.Collapsed;categories.Visibility=Visibility.Visible;SettingsScroll.ScrollToTop();UiMotion.Enter(categories,-12,true);};
        foreach(var section in sections)
        {
            section.Body.Visibility=Visibility.Collapsed;page.Children.Add(section.Body);
            var row=new Grid();row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var copy=new StackPanel();copy.Children.Add(new TextBlock{Text=section.Name,FontSize=16,FontWeight=FontWeights.SemiBold});
            string description=section.Description.Length>0?section.Description:section.Name switch{"Автозапуск и автоматика"=>"Запуск при входе и резервный сервер","Режим покоя"=>"Затухание окна по таймеру","Оверлей"=>"Скорость VPN поверх окон","Трей"=>"Значок Tunnelito рядом с часами",_=>""};
            if(description.Length>0)copy.Children.Add(new TextBlock{Text=description,TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(0,2,0,0)});
            row.Children.Add(copy);var arrow=new TextBlock{Text="›",FontSize=23,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(16,0,0,0)};Grid.SetColumn(arrow,1);row.Children.Add(arrow);
            var button=new Button{Content=row,Style=(Style)FindResource("Plain"),HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,0,2)};
            button.Click+=(sender,e)=>{
                if(!BuildEdition.Developer && App.UseOrbitUi && section.Name=="Подключение")
                {
                    OrbitOpenConnection(button,e);
                    return;
                }
                foreach(UIElement body in page.Children)body.Visibility=Visibility.Collapsed;section.Body.Visibility=Visibility.Visible;pageTitle.Text=section.Name;categories.Visibility=Visibility.Collapsed;content.Visibility=Visibility.Visible;pageHeader.Visibility=Visibility.Visible;SettingsScroll.ScrollToTop();UiMotion.Enter(content,12,true);};categories.Children.Add(button);
        }
        SettingsPage.Children.Add(categories);SettingsPage.Children.Add(content);
    }
}
