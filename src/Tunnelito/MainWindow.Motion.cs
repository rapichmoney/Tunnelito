using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Tunnelito;

internal static class UiMotion
{
    internal static bool Enabled => App.Motion;

    internal static DoubleAnimation Curve(double from, double to, int ms) =>
        new(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

    internal static void Enter(FrameworkElement view, double distance = 8, bool horizontal = false, double opacity = .35)
    {
        if (!Enabled || !view.IsVisible) return;
        var fade = Curve(opacity, (double)view.GetAnimationBaseValue(UIElement.OpacityProperty), 320);
        view.BeginAnimation(UIElement.OpacityProperty, fade);
        if (view.RenderTransform == Transform.Identity) view.RenderTransform = new TranslateTransform();
        if (view.RenderTransform is TranslateTransform shift && !shift.IsFrozen)
            shift.BeginAnimation(horizontal ? TranslateTransform.XProperty : TranslateTransform.YProperty,
                Curve(distance, 0, 335));
    }
}

public partial class MainWindow
{
    FrameworkElement? exitingPage;
    int pendingPage;
    readonly System.Windows.Threading.DispatcherTimer resumeScene = new() { Interval = TimeSpan.FromMilliseconds(390) };

    void PauseScene()
    {
        if (legacyUi || !App.Motion) return;
        OrbitScene.PauseForNavigation(true);
        resumeScene.Stop();
        resumeScene.Start();
    }

    void CancelPageExit()
    {
        if (exitingPage is not { } page) return;
        exitingPage = null;
        page.BeginAnimation(OpacityProperty, null);
    }

    void NavigateWithMotion(int index)
    {
        if (!App.Motion || !IsLoaded || (!legacyUi && OrbitSettingsDrawer.IsHitTestVisible &&
            OrbitSettingsDrawer.Visibility == Visibility.Visible))
        {
            SelectPage(index);
            return;
        }
        pendingPage = index;
        if (exitingPage != null) return;
        FrameworkElement outgoing = !legacyUi && OrbitHome.IsVisible ? OrbitHome :
            !legacyUi && OrbitConnectionPage.IsVisible ? OrbitConnectionPage :
            AdvancedHost.IsVisible ? AdvancedHost : Scroller;
        if (index == currentPage && (outgoing == OrbitHome || outgoing == Scroller)) return;
        PauseScene();
        int originalPage = currentPage;
        exitingPage = outgoing;
        var fade = UiMotion.Curve(outgoing.Opacity, .12, 115);
        fade.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        fade.FillBehavior = FillBehavior.HoldEnd;
        fade.Completed += (_, _) =>
        {
            if (exitingPage != outgoing) return;
            CancelPageExit();
            if (leaving) return;
            SelectPage(pendingPage);
            if (outgoing.IsVisible && (outgoing == OrbitHome || pendingPage == currentPage && outgoing == Scroller && originalPage == pendingPage)) UiMotion.Enter(outgoing);
        };
        outgoing.BeginAnimation(OpacityProperty, fade);
    }

    void InitializeTransitions()
    {
        resumeScene.Tick += (_, _) =>
        {
            resumeScene.Stop();
            if (OrbitHome.IsVisible) OrbitScene.PauseForNavigation(false);
        };
        Closed += (_, _) => resumeScene.Stop();
        foreach (var panel in new FrameworkElement[] { HomePage, ProfilesPage, AppsPage, ConnectionsPage,
            OrbitHome, OrbitWelcome, OrbitConnectionPage, AdvancedHost, JournalPanel, HealthBanner })
        {
            panel.IsVisibleChanged += (_, e) =>
            {
                if (!initialized || !(bool)e.NewValue || !IsLoaded) return;
                if (panel == OrbitHome && !legacyUi)
                {
                    if (App.Motion) PauseScene();
                    else OrbitScene.PauseForNavigation(false);
                }
                if (!App.Motion) return;
                // Keep the first layout pass outside the transition clock.
                panel.BeginAnimation(OpacityProperty, new DoubleAnimation(.12, .12, TimeSpan.Zero));
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                {
                    panel.BeginAnimation(OpacityProperty, null);
                    if (!panel.IsVisible || !App.Motion) return;
                    if (panel == OrbitHome) PauseScene();
                    UiMotion.Enter(panel, 13, opacity: .12);
                }));
            };
        }

    }

    void SwitchAboutPage(object sender,RoutedEventArgs e) => SetAboutPage(AboutInfo.Visibility!=Visibility.Visible);

    void SetAboutPage(bool info)
    {
        AboutTitle.Text=info?"О программе":"Что нового?";
        AboutSwitch.Content=info?"Что нового?":"О программе";
        ReleaseHistory.Visibility=info?Visibility.Collapsed:Visibility.Visible;
        AboutInfo.Visibility=info?Visibility.Visible:Visibility.Collapsed;
        ChangesScroll.ScrollToTop();
    }

    void ShowChanges(object sender, RoutedEventArgs e)
    {
        AboutFolder.Text=backend.ModernStore.Folder;
        AboutUpdates.Content=backend.ModernHasUpdate ? "Доступно обновление" : "Обновления";
        SetAboutPage(false);
        ChangesOverlay.BeginAnimation(OpacityProperty, null);
        ChangesOverlay.IsHitTestVisible = true;
        ChangesOverlay.Visibility = Visibility.Visible;
        Shell.IsEnabled = false;
        ChangesClose.Focus();
        if (!UiMotion.Enabled) return;
        ChangesOverlay.BeginAnimation(OpacityProperty, UiMotion.Curve(0, 1, 180));
        UiMotion.Enter(ChangesCard, 10, opacity: .8);
    }

    void ChangesBackground(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == ChangesOverlay) CloseChanges();
        e.Handled = true;
    }

    void HideChanges(object sender, RoutedEventArgs e) => CloseChanges();

    void CloseChanges()
    {
        ChangesOverlay.IsHitTestVisible = false;
        Shell.IsEnabled = true;
        VersionButton.Focus();
        if (!UiMotion.Enabled) { ChangesOverlay.Visibility = Visibility.Collapsed; return; }
        var fade = UiMotion.Curve(ChangesOverlay.Opacity, 0, 135);
        fade.Completed += (_, _) =>
        {
            if (!ChangesOverlay.IsHitTestVisible) ChangesOverlay.Visibility = Visibility.Collapsed;
        };
        ChangesOverlay.BeginAnimation(OpacityProperty, fade);
    }

    double modeDestination = double.NaN;
    void MoveMode(double target)
    {
        if (OrbitMotion && modeDestination == target) return;
        modeDestination = target;
        double from = OrbitModePillShift.X;
        OrbitModePillShift.X = target;
        OrbitModePillShift.BeginAnimation(TranslateTransform.XProperty,
            OrbitMotion && from != target ? UiMotion.Curve(from, target, 250) : null);
    }

    static void ChangeLabel(System.Windows.Controls.TextBlock label, string value)
    {
        if (label.Text == value) return;
        label.Text = value;
        UiMotion.Enter(label, 3, opacity: .55);
    }
}