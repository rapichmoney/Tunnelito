using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Tunnelito;

public sealed class AppUpdateConsentWindow : ThemedWindow
{
    public AppUpdateConsentWindow(AppRelease release)
    {
        Title = "Обновление Tunnelito"; Width = 490; Height = 400; MinHeight = 320; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = DesktopNotice.Make(20,20,20);
        Foreground = DesktopNotice.Make(235,235,235);
        var panel = new DockPanel { Margin = new Thickness(24) }; Content = panel;
        var heading = new TextBlock { Foreground = DesktopNotice.Accent, Text = "Доступна версия " + release.Version, FontSize = 22, FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        var warning = new TextBlock { Foreground = DesktopNotice.Make(198,198,198), Text = "Установщик загрузится с GitHub и пройдёт проверку SHA-256. На время установки VPN и zapret отключатся. После установки приложение откроется снова.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 18) };
        DockPanel.SetDock(warning, Dock.Top); panel.Children.Add(warning);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
        var later = new Button { Content = "Позже", IsCancel = true, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetAutomationId(later, "DeclineAppUpdate"); later.Click += (_, _) => DialogResult = false; actions.Children.Add(later);
        var install = new Button { Content = "Обновить", Background = DesktopNotice.Accent, BorderBrush = DesktopNotice.Accent, Foreground = DesktopNotice.Make(12,24,16), FontWeight = FontWeights.SemiBold };
        AutomationProperties.SetAutomationId(install, "ApproveAppUpdate"); install.Click += (_, _) => DialogResult = true; actions.Children.Add(install);
        panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new TextBlock { Foreground = Foreground, Text = release.Notes.Length > 0 ? release.Notes : "Описание изменений не опубликовано.", TextWrapping = TextWrapping.Wrap } });
    }
}
