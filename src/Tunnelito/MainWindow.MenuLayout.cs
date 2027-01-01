using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tunnelito;
public partial class MainWindow
{
    bool settingsDetail;

    void OpenSettingsDetail(int tab, string title, Button sender, RoutedEventArgs e)
    {
        if (tab == 0) OrbitOpenConnection(sender,e);
        else ShowAdvanced(tab);
        settingsDetail=true;
        AdvancedTitle.Text=title;
        var back=tab==0 ? ConnectionBack : AdvancedBack;
        back.Content="Назад к настройкам";
        back.Focus();
    }

    void CloseServerActions()
    {
        if (ServerActionPanel.Visibility!=Visibility.Visible) return;
        if (ServerActionPanel.IsKeyboardFocusWithin) ServerActions.Focus();
        ServerActionPanel.Visibility=Visibility.Collapsed;
        ActionArrow.RenderTransform=Transform.Identity;
        ServerActionList.Children.Clear();
    }

    void OpenServerActions(object sender,RoutedEventArgs e)
    {
        if (ServerActionPanel.IsVisible) { CloseServerActions(); return; }
        void Item(string title,string icon,RoutedEventHandler action,string hint="",bool enabled=false)
        {
            var row=new DockPanel();
            var color=enabled ? new SolidColorBrush(Color.FromRgb(117,199,147)) : (Brush)FindResource("Muted");
            var glyph=new System.Windows.Shapes.Path
            {
                Data=Geometry.Parse(icon), Stroke=color, StrokeThickness=1.5,
                StrokeLineJoin=PenLineJoin.Round, StrokeStartLineCap=PenLineCap.Round, StrokeEndLineCap=PenLineCap.Round,
                Width=21,Height=21,Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center
            };
            row.Children.Add(glyph);
            if (hint.Length>0)
            {
                var label=new TextBlock{Text=hint,Foreground=color,FontSize=12,VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(label,Dock.Right);
                row.Children.Add(label);
            }
            row.Children.Add(new TextBlock{Text=title,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap});
            var button=new Button{Content=row,Style=(Style)FindResource("Plain"),MinHeight=38,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(9,5,9,5)};
            System.Windows.Automation.AutomationProperties.SetName(button,title+" "+hint);
            button.Click+=(source,args)=>{CloseServerActions();action(source,args);};
            ServerActionList.Children.Add(button);
        }
        Item("Вставить из буфера","M7,4 H4 V18 H16 V4 H13 M7,2 H13 V6 H7 Z M7,10 H13 M7,14 H11",PasteFromClipboard,"Ctrl+V");
        Item("Импорт из файла","M4,2 H12 L17,7 V18 H4 Z M12,2 V7 H17 M7,11 H13 M7,14 H12",backend.SidebarImportFile);
        Item("Добавить подписку","M8,6 L10,4 A4,4 0 0 1 16,10 L14,12 M6,8 L4,10 A4,4 0 0 0 10,16 L12,14 M7,13 L13,7",backend.SidebarSubscription);
        Item(backend.AutoRefreshSubscriptions ? "Выключить автообновление подписок" : "Включить автообновление подписок",
            "M16,8 A6,6 0 1 0 16,13 M16,3 V8 H11",backend.ToggleSubscriptionRefresh);
        Item("Создать профиль","M10,3 V17 M3,10 H17",backend.SidebarCreateProfile);
        ServerActionList.Children.Add(new Border{Height=1,Background=new SolidColorBrush(Color.FromRgb(51,51,51)),Margin=new Thickness(10,5,10,5)});
        var cancel=snapshotCancel;
        Item(snapshotBusy?"Отменить проверку":"Проверить все серверы","M1,10 H5 L8,3 L12,17 L15,10 H19",async (_,_)=>{
            if(cancel!=null)
            {
                if(ReferenceEquals(cancel,snapshotCancel))cancel.Cancel();
                return;
            }
            await RunProbe(backend.ModernStore.Profiles.Where(IsOrbitServer).ToArray(),null);
        });
        bool auto=backend.ModernStore.Settings.AutoServer;
        Item("Автовыбор сервера","M3,5 H6 C10,5 10,15 14,15 H18 M15,12 L18,15 L15,18 M3,15 H6 L8,12 M12,8 L14,5 H18 M15,2 L18,5 L15,8",
            OrbitAutoClick,auto?"Вкл.":"Выкл.",auto);
        ActionArrow.RenderTransform=new RotateTransform(180);
        ServerActionPanel.Visibility=Visibility.Visible;
        ((Button)ServerActionList.Children[0]).Focus();
        UiMotion.Enter(ServerActionPanel,6,opacity:.85);
    }

    void InitializeMenuLayout()
    {
        PreviewMouseDown+=(_,_)=>{
            if (!ServerActions.IsMouseOver && !ServerActionPanel.IsMouseOver) CloseServerActions();
        };
        PreviewKeyDown+=(_,e)=>{
            if (e.Key!=System.Windows.Input.Key.Escape || !ServerActionPanel.IsVisible) return;
            CloseServerActions();
            e.Handled=true;
        };
        Deactivated+=(_,_)=>CloseServerActions();
        ServerActions.IsVisibleChanged+=(_,_)=>{ if (!ServerActions.IsVisible) CloseServerActions(); };
        var bottom=(StackPanel)Navigation.Parent;
        HomeNav.Content="Обзор подключения";
        foreach (var button in Navigation.Children.OfType<Button>())
        {
            if (button.Tag?.ToString()=="2") button.Content="Маршруты приложений";
            if (button.Tag?.ToString()=="1") button.Content="Подписки и профили";
        }

        var buttons = Navigation.Children.OfType<Button>().Concat(bottom.Children.OfType<Button>()).ToArray();
        foreach (var button in buttons)
        {
            button.Height=38;
            button.Padding=new Thickness(12,5,12,5);
            button.Margin=new Thickness(0);
        }
        var items=buttons.Select(b=>(Button:b,b.Height,b.Margin,b.Padding,b.MinHeight)).ToArray();
        var divider=(Border)bottom.Children[0];
        var toolHeader=(Grid)OrbitServerTools.Children[0];
        var headerMargin=toolHeader.Margin;
        var searchLabel=OrbitServerTools.Children.OfType<TextBlock>().First();
        var searchMargin=OrbitServerSearch.Margin;

        bool compact=false;
        OrbitSidebar.SizeChanged+=(_,e)=>
        {
            bool small=e.NewSize.Height<650;
            if(compact==small)return;
            compact=small;
            searchLabel.Visibility=small?Visibility.Collapsed:Visibility.Visible;
            OrbitServerSearch.ToolTip=searchLabel.Text;
            OrbitServerSearch.Margin=small?new Thickness(3,0,3,4):searchMargin;

            OrbitSidebar.Padding=small?new Thickness(14,6,14,4):new Thickness(14,18,14,12);
            divider.Margin=new Thickness(8,small?4:12,8,small?4:10);
            toolHeader.Margin=small?new Thickness(6,0,0,3):headerMargin;
            foreach(var item in items)
            {
                item.Button.MinHeight=small?28:item.MinHeight;
                item.Button.Height=small?30:item.Height;
                item.Button.Padding=small?new Thickness(12,3,12,3):item.Padding;
                item.Button.Margin=small?new Thickness(0):item.Margin;
            }
        };

        var original=SettingsPage.Children.Cast<UIElement>().ToArray();SettingsPage.Children.Clear();
        var protection=original[0];
        var appearance=new StackPanel();
        var updates=new StackPanel();
        var windowOptions=new StackPanel();
        var experimental = new StackPanel();
        void AddExperimentalSection(string title, UIElement body)
        {
            experimental.Children.Add(new TextBlock
            {
                Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, experimental.Children.Count == 0 ? 0 : 20, 0, 8)
            });
            experimental.Children.Add(body);
        }
        var sections=new List<(string Name,string Description,UIElement? Body,int Tab)>();
        void AddPage(string name,string description,UIElement body) => sections.Add((name,description,body,-1));
        void AddDetail(string name,string description,int tab) => sections.Add((name,description,null,tab));
        bool connectionSeen=false;
        foreach(var item in original.Skip(1))
        {
            if(item is Button {Content:"Подключение и DNS"})
            {
                connectionSeen=true;
                AddDetail("Подключение","Режим VPN и стратегия zapret",0);
                AddDetail("DNS и профиль","Параметры выбранного сервера",1);
                if (BuildEdition.Developer) AddDetail("Диагностика","Маршруты и параметры обхода",4);
            }
            else if(item is StackPanel {Tag:"ExperimentalCertificates"} certificates)
                AddExperimentalSection("Сертификат Tunnelito", certificates);
            else if(item is StackPanel https && https.Children.OfType<TextBlock>().Any(t=>t.Text=="Зависимые запросы HTTPS"))
                AddPage("HTTPS и сертификаты","Перехват, исключения и доверие",https);
            else if(!connectionSeen)appearance.Children.Add(item);
            else if(item is Expander expander)
            {
                var body=(UIElement)expander.Content;expander.Content=null;
                var name=expander.Header?.ToString()??"Параметры";
                if (name is "Трей" or "Режим покоя")
                {
                    windowOptions.Children.Add(new TextBlock { Text=name, FontSize=16, FontWeight=FontWeights.SemiBold,
                        Margin=new Thickness(0,windowOptions.Children.Count==0?0:20,0,8) });
                    ((FrameworkElement)body).Margin=new Thickness(0);
                    windowOptions.Children.Add(body);
                }
                else if (name == "Оверлей") AddExperimentalSection(name, body);
                else AddPage(name,"",body);
            }
            else updates.Children.Add(item);
        }
        if (protection is Border guard)
        {
            guard.Padding = new Thickness(0);
            guard.Background = Brushes.Transparent;
            guard.BorderThickness = new Thickness(0);
        }
        foreach (var group in new[] { appearance, updates })
        {
            foreach (var line in group.Children.OfType<Border>().Where(b=>b.Height==1).ToArray())
                group.Children.Remove(line);
        }
        sections.Insert(1,("Защита","Блокировка интернета при сбое VPN",protection,-1));
        AddPage("Поведение окна","Режим покоя и значок в трее",windowOptions);
        AddPage("Оформление","Фон, движение и страна",appearance);
        var repair=updates.Children.OfType<StackPanel>().FirstOrDefault();
        if (repair!=null)
        {
            updates.Children.Remove(repair);
            AddPage("Восстановление","Переустановка компонентов VPN и zapret",repair);
        }
        var bypass = new Button { Content = "Выбрать приложения", HorizontalAlignment = HorizontalAlignment.Left };
        bypass.Click += (_, _) => MullvadLabWindow.ShowFor(this, backend.ModernSession.Bypass);
        AddExperimentalSection("Обход TUN", bypass);
        AddExperimentalSection("Прокси для Telegram", CreateTelegramProxySettings());
        AddPage("Экспериментальные функции","Обход TUN, прокси для Telegram и оверлей",experimental);
        AddDetail("Обновления","Версия приложения и журнал изменений",6);
        var categories=new StackPanel();var content=new StackPanel();
        var back=new Button{Content="Назад к настройкам",MinHeight=44,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(14,10,14,10),Margin=new Thickness(0,0,0,16),ToolTip="Вернуться к списку настроек"};
        System.Windows.Automation.AutomationProperties.SetName(back,"Назад к настройкам");
        var backLayout=new Grid();backLayout.ColumnDefinitions.Add(new(){Width=new GridLength(24)});backLayout.ColumnDefinitions.Add(new());
        backLayout.Children.Add(new System.Windows.Shapes.Path{Data=Geometry.Parse("M8,1 L1,8 L8,15 M1,8 L16,8"),Stroke=(Brush)FindResource("Ink"),StrokeThickness=1.5,Width=17,Height=17,VerticalAlignment=VerticalAlignment.Center});
        var backText=new TextBlock{Text="Назад к настройкам",VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(backText,1);backLayout.Children.Add(backText);back.Content=backLayout;
        var pageTitle=DrawerTitle;
        var page=new StackPanel{Margin=new Thickness(0,0,12,8)};content.Children.Add(page);
        var pageHeader=new StackPanel{Visibility=Visibility.Collapsed};pageHeader.Children.Add(back);
        var settingsDock=(DockPanel)OrbitSettingsDrawer.Child;DockPanel.SetDock(pageHeader,Dock.Top);settingsDock.Children.Insert(1,pageHeader);
        RegisterName("SettingsCategories",categories);RegisterName("SettingsCategoryPage",page);RegisterName("SettingsCategoryBack",back);
        content.Visibility=Visibility.Collapsed;
        back.Click+=(_,_)=>{DrawerTitle.Text="Настройки";content.Visibility=Visibility.Collapsed;pageHeader.Visibility=Visibility.Collapsed;categories.Visibility=Visibility.Visible;SettingsScroll.ScrollToTop();UiMotion.Enter(categories,-12,true);};
        foreach(var section in sections)
        {
            if (section.Body is FrameworkElement bodyRoot) bodyRoot.Margin = new Thickness(0);
            if (section.Body!=null) { section.Body.Visibility=Visibility.Collapsed;page.Children.Add(section.Body); }
            var row=new Grid();row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var copy=new StackPanel();copy.Children.Add(new TextBlock{Text=section.Name,FontSize=16,FontWeight=FontWeights.SemiBold});
            string description=section.Description.Length>0?section.Description:section.Name switch{"Автозапуск и автоматика"=>"Запуск при входе и резервный сервер","Режим покоя"=>"Затухание окна по таймеру","Оверлей"=>"Скорость VPN поверх окон","Трей"=>"Значок Tunnelito рядом с часами",_=>""};
            if(description.Length>0)copy.Children.Add(new TextBlock{Text=description,TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(0,2,0,0)});
            if (section.Tab==6)
            {
                updates.Children.Remove(OrbitUpdateStatus);
                OrbitUpdateStatus.Margin=new Thickness(0,2,0,0);
                copy.Children.RemoveAt(1);
                copy.Children.Add(OrbitUpdateStatus);
            }
            row.Children.Add(copy);var arrow=new TextBlock{Text="›",FontSize=23,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(16,0,0,0)};Grid.SetColumn(arrow,1);row.Children.Add(arrow);
            var button=new Button{Content=row,Style=(Style)FindResource("Plain"),HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,0,2)};
            button.Click+=(sender,e)=>{
                if(section.Body==null)
                {
                    OpenSettingsDetail(section.Tab,section.Name,button,e);
                    return;
                }
                foreach(UIElement body in page.Children)body.Visibility=Visibility.Collapsed;section.Body.Visibility=Visibility.Visible;pageTitle.Text=section.Name;categories.Visibility=Visibility.Collapsed;content.Visibility=Visibility.Visible;pageHeader.Visibility=Visibility.Visible;SettingsScroll.ScrollToTop();UiMotion.Enter(content,12,true);};categories.Children.Add(button);
        }
        SettingsPage.Children.Add(categories);SettingsPage.Children.Add(content);
    }
}
