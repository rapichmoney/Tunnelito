using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Tunnelito;

internal sealed class ButtonHoverOutline : Adorner
{
    static ButtonHoverOutline? active;
    static readonly Pen[] GreenTrail = CreateTrail(Color.FromRgb(117, 199, 147));
    static readonly Pen[] WhiteTrail = CreateTrail(Colors.White);

    static Pen[] CreateTrail(Color color) => Enumerable.Range(1, 16).Select(index =>
    {
        var strength = Math.Sin(Math.PI * index / 17);
        var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * strength * strength), color.R, color.G, color.B)), 2)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }).ToArray();

    static readonly bool Preview = Environment.GetCommandLineArgs().Contains("--preview-update-notice", StringComparer.Ordinal);
    static bool Animate => Preview || App.Motion && SystemParameters.ClientAreaAnimation;
    static readonly Pen GreenStill = CreateStillPen(DesktopNotice.Accent);
    static readonly Pen WhiteStill = CreateStillPen(Brushes.White);

    static Pen CreateStillPen(Brush color)
    {
        var pen = new Pen(color, 2);
        pen.Freeze();
        return pen;
    }

    readonly AdornerLayer layer;
    readonly Stopwatch clock = Stopwatch.StartNew();
    Rect bounds;
    Point[] samples = [];

    ButtonHoverOutline(Button button, AdornerLayer layer) : base(button)
    {
        this.layer = layer;
        IsHitTestVisible = false;
        Focusable = false;
    }

    static ButtonHoverOutline()
    {
        EventManager.RegisterClassHandler(typeof(Button), Mouse.MouseEnterEvent, new MouseEventHandler(Enter));
        EventManager.RegisterClassHandler(typeof(Button), Mouse.MouseLeaveEvent, new MouseEventHandler(Leave));
    }

    internal static void Initialize() { }

    static void Enter(object sender, MouseEventArgs e)
    {
        if (sender is not Button button || !button.IsEnabled ||
            AdornerLayer.GetAdornerLayer(button) is not { } layer) return;
        active?.Detach();
        var outline = new ButtonHoverOutline(button, layer);
        layer.Add(outline);
        active = outline;
        CompositionTarget.Rendering += outline.RenderFrame;
    }

    static void Leave(object sender, MouseEventArgs e)
    {
        if (active is { } outline && ReferenceEquals(sender, outline.AdornedElement)) outline.Detach();
    }

    void Detach()
    {
        CompositionTarget.Rendering -= RenderFrame;
        layer.Remove(this);
        if (ReferenceEquals(active, this)) active = null;
    }

    void RenderFrame(object? sender, EventArgs args)
    {
        if (AdornedElement is not Button { IsVisible: true, IsEnabled: true, IsMouseOver: true })
            Detach();
        else if (Animate) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var size = AdornedElement.RenderSize;
        if (size.Width <= 2 || size.Height <= 2) return;
        var rect = new Rect(1, 1, size.Width - 2, size.Height - 2);
        var radius = Math.Min(7, Math.Min(rect.Width, rect.Height) / 2);
        var button = (Button)AdornedElement;
        var white = button.Background is SolidColorBrush fill &&
            fill.Color.G > fill.Color.R + 15 && fill.Color.G > fill.Color.B + 12;
        var trail = white ? WhiteTrail : GreenTrail;
        if (!Animate)
        {
            drawingContext.DrawRoundedRectangle(null, white ? WhiteStill : GreenStill, rect, radius, radius);
            return;
        }
        if (rect != bounds || samples.Length == 0)
        {
            bounds = rect;
            var path = PathGeometry.CreateFromGeometry(new RectangleGeometry(rect, radius, radius));
            samples = new Point[256];
            for (int i = 0; i < samples.Length; i++)
                path.GetPointAtFractionLength(i / (double)samples.Length, out samples[i], out _);
        }
        var head = (int)(clock.Elapsed.TotalSeconds / 2.8 % 1 * samples.Length);
        for (int i = 0; i < trail.Length; i++)
        {
            var start = head - 48 + i * 3;
            for (int step = 0; step < 3; step++)
            {
                var index = (start + step + samples.Length) % samples.Length;
                drawingContext.DrawLine(trail[i], samples[index], samples[(index + 1) % samples.Length]);
            }
        }
    }
}
