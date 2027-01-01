using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Tunnelito;

// A single visual follows the rounded edge. Only the leading part is bright.
// No extra layout passes or per-frame PointCollections for the individual strokes.
internal sealed class UpdateNoticeOutline : FrameworkElement
{
    const double LapSeconds = 2.8;
    const int Samples = 512;
    const int Steps = 24;
    const int LinesPerStep = 5;
    const double Stroke = 2.5;
    readonly Stopwatch clock = new();
    readonly Point[] points = new Point[Samples];
    readonly Pen[] pens = new Pen[Steps];
    bool rendering;

    internal UpdateNoticeOutline(Brush color)
    {
        IsHitTestVisible = false;
        Focusable = false;
        for (int i = 0; i < Steps; i++)
        {
            double t = (i + 1.0) / Steps;
            var ink = color.CloneCurrentValue();
            ink.Opacity = t * t * (3 - 2 * t);
            var pen = new Pen(ink, Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            pens[i] = pen;
        }
        Loaded += (_, _) => SetRendering(IsVisible);
        IsVisibleChanged += (_, _) => SetRendering(IsLoaded && IsVisible);
        Unloaded += (_, _) => SetRendering(false);
    }

    void SetRendering(bool visible)
    {
        if (rendering == visible) return;
        rendering = visible;
        if (visible)
        {
            clock.Start();
            CompositionTarget.Rendering += Tick;
        }
        else
        {
            CompositionTarget.Rendering -= Tick;
            clock.Stop();
        }
    }

    void Tick(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (ActualWidth <= Stroke || ActualHeight <= Stroke) return;
        double inset = Stroke / 2;
        var rect = new Rect(inset, inset, ActualWidth - Stroke, ActualHeight - Stroke);
        double radius = Math.Min(18 - inset, Math.Min(rect.Width, rect.Height) / 2);
        var path = PathGeometry.CreateFromGeometry(new RectangleGeometry(rect, radius, radius));
        for (int i = 0; i < Samples; i++)
            path.GetPointAtFractionLength(i / (double)Samples, out points[i], out _);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= Stroke || ActualHeight <= Stroke) return;
        double phase = (clock.Elapsed.TotalSeconds / LapSeconds % 1) * Samples;
        double fraction = phase - Math.Floor(phase);
        int start = (int)phase + Samples - Steps * LinesPerStep;
        Point At(int index)
        {
            var a = points[index % Samples];
            return a + (points[(index + 1) % Samples] - a) * fraction;
        }

        Point from = At(start);
        foreach (var pen in pens)
        {
            for (int j = 0; j < LinesPerStep; j++)
            {
                Point to = At(++start);
                dc.DrawLine(pen, from, to);
                from = to;
            }
        }
    }
}
