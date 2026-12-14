using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Tunnelito;

public sealed class RouteMark : Viewbox
{
    static readonly Brush Green = new SolidColorBrush(Color.FromRgb(117,199,147));
    static readonly Brush Idle = new SolidColorBrush(Color.FromRgb(222,222,222));
    static readonly Geometry Line = Geometry.Parse("M5,23 L11,23 Q16,23 16,18 L16,14 Q16,9 21,9 L27,9");
    readonly Path wire = new() { Data = Line, StrokeThickness = 2.3, Stroke = Idle };
    readonly Path fill = new() { Data = Line, StrokeThickness = 2.3, Stroke = Green,
        StrokeDashArray = new DoubleCollection { 15, 15 }, StrokeDashOffset = 15 };
    readonly Ellipse start = new() { Width = 6, Height = 6, Fill = Idle };
    readonly Ellipse end = new() { Width = 6, Height = 6, StrokeThickness = 2, Stroke = Idle };
    bool wasBusy, wasRunning, motion = true;
    int generation;
    public bool IsDrawing { get; private set; }

    public bool Motion
    {
        get => motion;
        set
        {
            if (motion == value) return;
            motion = value;
            if (!value) Paint(false);
        }
    }

    public RouteMark()
    {
        var canvas = new Canvas { Width = 32, Height = 32 };
        Child = canvas;
        Stretch = Stretch.Uniform;
        Canvas.SetLeft(start, 2);
        Canvas.SetTop(start, 20);
        Canvas.SetLeft(end, 24);
        Canvas.SetTop(end, 6);
        canvas.Children.Add(wire);
        canvas.Children.Add(fill);
        canvas.Children.Add(start);
        canvas.Children.Add(end);
    }

    void Paint(bool animate)
    {
        int stamp = ++generation;
        bool active = wasRunning && !wasBusy;
        IsDrawing = false;
        wire.BeginAnimation(OpacityProperty, null);
        wire.Stroke = active && !animate ? Green : Idle;
        fill.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
        fill.StrokeDashOffset = active ? 0 : 15;
        start.Fill = active ? Green : Idle;
        end.Fill = active ? Green : null;
        end.Stroke = active ? Green : Idle;
        end.BeginAnimation(OpacityProperty, null);
        end.Opacity = 1;
        if (!animate) return;
        if (wasBusy)
        {
            IsDrawing = true;
            var pulse = UiMotion.Curve(.32, 1, 480);
            pulse.Completed += (_, _) => { if (stamp == generation) IsDrawing = false; };
            wire.BeginAnimation(OpacityProperty, pulse);
        }
        else if (active)
        {
            var draw = UiMotion.Curve(15, 0, 420);
            draw.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
            draw.Completed += (_, _) => { if (stamp == generation) wire.Stroke = Green; };
            fill.BeginAnimation(Shape.StrokeDashOffsetProperty, draw);
            var arrival = UiMotion.Curve(0, 1, 110);
            end.Opacity = 0;
            arrival.BeginTime = TimeSpan.FromMilliseconds(315);
            arrival.Completed += (_, _) => { if (stamp == generation) end.Opacity = 1; };
            end.BeginAnimation(OpacityProperty, arrival);
        }
    }

    public void SetState(bool busy, bool running)
    {
        if (busy == wasBusy && running == wasRunning) return;
        wasBusy = busy;
        wasRunning = running;
        Paint(Motion);
        ToolTip = busy ? "Переключение подключения" : running
            ? "Ядро запущено. Интернет проверяется отдельно через HTTPS." : "Подключение выключено";
    }
}