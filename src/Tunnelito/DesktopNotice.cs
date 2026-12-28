using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Tunnelito;

internal sealed class DesktopNotice : ThemedWindow
{
    internal static readonly Brush Accent = Make(117,199,147);
    internal static readonly Brush Warning = Make(230,185,113);
    internal static Brush Make(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r,g,b));
        brush.Freeze();
        return brush;
    }

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(8) };

    internal DesktopNotice(string heading, string message, Brush accent, Action open, Action? later = null)
    {
        Title = "Tunnelito";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Width = Math.Min(380, SystemParameters.WorkArea.Width - 32);
        SizeToContent = SizeToContent.Height;
        var panel = new DockPanel();
        var slide = new TranslateTransform();
        var card = new Border { Background = Make(22,22,22), CornerRadius = new CornerRadius(18),
            RenderTransform = slide, BorderBrush = Make(60,60,60), BorderThickness = new Thickness(1),
            Padding = new Thickness(16,12,10,14), Child = panel };
        var viewport = new Grid { ClipToBounds = true };
        viewport.Children.Add(card);
        Content = viewport;
        var close = new Button { Content = "×", FontSize = 21, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, Width = 34, Height = 34,
            MinHeight = 0, MinWidth = 0, VerticalAlignment = VerticalAlignment.Top, ToolTip = "Закрыть" };
        System.Windows.Automation.AutomationProperties.SetName(close,"Закрыть уведомление");
        close.Click += (_,_) => Close();
        DockPanel.SetDock(close,Dock.Right);
        panel.Children.Add(close);
        var body = new StackPanel { Margin = new Thickness(0,0,10,0), Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand };
        panel.Children.Add(body);
        body.Children.Add(new TextBlock { Text = "Tunnelito", Foreground = accent, FontWeight = FontWeights.SemiBold, FontSize = 13 });
        body.Children.Add(new TextBlock { Text = heading, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, FontSize = 16, Margin = new Thickness(0,6,0,4) });
        body.Children.Add(new TextBlock { Text = message, Foreground = Make(204,204,204), TextWrapping = TextWrapping.Wrap,
            FontSize = 14, MaxHeight = 100, TextTrimming = TextTrimming.CharacterEllipsis });
        if (later == null)
            body.MouseLeftButtonUp += (_,_) => { Close(); open(); };
        else
        {
            body.Cursor = System.Windows.Input.Cursors.Arrow;
            var actions = new WrapPanel { Margin = new Thickness(0,12,0,0) };
            var review = new Button { Content = "Обновить", Margin = new Thickness(0,0,8,0) };
            review.Click += (_,_) => { Close(); open(); };
            var dismiss = new Button { Content = "Позже" };
            dismiss.Click += (_,_) => { Close(); later(); };
            actions.Children.Add(review);
            actions.Children.Add(dismiss);
            body.Children.Add(actions);
        }
        SizeChanged += (_,_) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 16;
            Top = area.Bottom - ActualHeight - 16;
        };
        timer.Tick += (_,_) => Close();
        MouseEnter += (_,_) => timer.Stop();
        MouseLeave += (_,_) => { if (later == null) timer.Start(); };
        Closed += (_,_) => timer.Stop();
        Loaded += (_,_) =>
        {
            if (App.Motion && SystemParameters.ClientAreaAnimation)
            {
                var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
                slide.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(ActualWidth + 16, 0, TimeSpan.FromMilliseconds(440)) { EasingFunction = easing });
                card.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = easing });
            }
            if (later != null)
            {
                if ((App.Motion && SystemParameters.ClientAreaAnimation) || Environment.GetCommandLineArgs().Contains("--preview-update-notice")) TraceOutline(viewport, slide, accent);
                else card.BorderBrush = accent;
            }
            else timer.Start();
        };
    }
    static void TraceOutline(Grid viewport, TranslateTransform slide, Brush accent)
    {
        const double thickness = 2;
        const double radius = 17;
        var width = viewport.ActualWidth - thickness;
        var height = viewport.ActualHeight - thickness;
        if (width <= 2 * radius || height <= 2 * radius) return;

        var inset = thickness / 2;
        var left = inset;
        var top = inset;
        var right = left + width;
        var bottom = top + height;
        var corner = new Size(radius, radius);
        var perimeter = new StreamGeometry();
        using (var path = perimeter.Open())
        {
            path.BeginFigure(new Point(left + width / 2, top), isFilled: false, isClosed: true);
            path.LineTo(new Point(right - radius, top), true, false);
            path.ArcTo(new Point(right, top + radius), corner, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(right, bottom - radius), true, false);
            path.ArcTo(new Point(right - radius, bottom), corner, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(left + radius, bottom), true, false);
            path.ArcTo(new Point(left, bottom - radius), corner, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(left, top + radius), true, false);
            path.ArcTo(new Point(left + radius, top), corner, 0, false, SweepDirection.Clockwise, true, true);
        }
        var trace = PathGeometry.CreateFromGeometry(perimeter);
        const int pointCount = 512;
        var points = Enumerable.Range(0, pointCount + 1).Select(index =>
        {
            trace.GetPointAtFractionLength(index / (double)pointCount, out var point, out _);
            return point;
        }).ToArray();
        const int segmentCount = 18;
        var trail = new Canvas { IsHitTestVisible = false, RenderTransform = slide };
        var segments = new System.Windows.Shapes.Polyline[segmentCount];
        for (int i = 0; i < segmentCount; i++)
        {
            var strength = Math.Sin(Math.PI * (i + 1) / (segmentCount + 1));
            segments[i] = new System.Windows.Shapes.Polyline
            {
                Stroke = accent, StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Opacity = strength * strength
            };
            trail.Children.Add(segments[i]);
        }
        viewport.Children.Add(trail);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        void Render(object? sender, EventArgs args)
        {
            var progress = (elapsed.Elapsed.TotalSeconds - 0.46) / 2.8;
            if (progress < 0) return;
            const int trailLength = 100;
            var head = progress * pointCount;
            if (head >= pointCount + trailLength)
            {
                CompositionTarget.Rendering -= Render;
                viewport.Children.Remove(trail);
                return;
            }
            for (int i = 0; i < segmentCount; i++)
            {
                var start = Math.Clamp((int)(head - trailLength + i * trailLength / (double)segmentCount), 0, pointCount);
                var end = Math.Clamp((int)(head - trailLength + (i + 1) * trailLength / (double)segmentCount), 0, pointCount);
                segments[i].Points = end > start ? new PointCollection(points[start..(end + 1)]) : new PointCollection();
            }
        }
        CompositionTarget.Rendering += Render;
        if (Window.GetWindow(viewport) is Window window)
            window.Closed += (_, _) => CompositionTarget.Rendering -= Render;
    }

}

public partial class MainWindow
{
    DesktopNotice? desktopNotice;
    void NotifyUpdate(string version)
    {
        desktopNotice?.Close();
        var popup = new DesktopNotice("Доступна версия " + version, "Посмотри, что изменилось в Tunnelito.", DesktopNotice.Accent,
            () => { ShowFromTray(); ShowAdvanced(6); backend.OfferUpdate(this); },
            () => backend.DeferUpdate(version));
        desktopNotice = popup;
        popup.Closed += (_,_) => desktopNotice = null;
        popup.Show();
    }
    void NotifyDesktop(string heading, string message, Brush accent)
    {
        if (leaving) return;
        desktopNotice?.Close();
        var popup = new DesktopNotice(heading, message, accent, ShowFromTray);
        desktopNotice = popup;
        popup.Closed += (_,_) => desktopNotice = null;
        popup.Show();
    }
}