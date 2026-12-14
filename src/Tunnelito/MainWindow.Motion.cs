using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Tunnelito;

internal static class UiMotion
{
    internal static bool Enabled => App.Motion && SystemParameters.ClientAreaAnimation;

    internal static DoubleAnimation Curve(double from, double to, int ms) =>
        new(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

    internal static void Enter(FrameworkElement view, double distance = 8, bool horizontal = false, double opacity = .35)
    {
        if (!Enabled || !view.IsVisible) return;
        view.BeginAnimation(UIElement.OpacityProperty, Curve(opacity, (double)view.GetAnimationBaseValue(UIElement.OpacityProperty), 190));
        if (view.RenderTransform == Transform.Identity) view.RenderTransform = new TranslateTransform();
        if (view.RenderTransform is TranslateTransform shift && !shift.IsFrozen)
            shift.BeginAnimation(horizontal ? TranslateTransform.XProperty : TranslateTransform.YProperty,
                Curve(distance, 0, 235));
    }
}

public partial class MainWindow
{
    void InitializeTransitions()
    {
        foreach (var panel in new FrameworkElement[] { HomePage, ProfilesPage, AppsPage, ConnectionsPage,
            OrbitHome, OrbitWelcome, OrbitConnectionPage, AdvancedHost, JournalPanel, HealthBanner })
        {
            panel.IsVisibleChanged += (_, e) =>
            {
                if (initialized && (bool)e.NewValue && IsLoaded) UiMotion.Enter(panel);
            };
        }
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && ChangesOverlay.IsVisible && ChangesOverlay.IsHitTestVisible && !quiet)
            {
                e.Handled = true;
                CloseChanges();
            }
        };
    }

    void ShowChanges(object sender, RoutedEventArgs e)
    {
        ChangesScroll.ScrollToTop();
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