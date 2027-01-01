using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tunnelito;

internal static partial class Program
{
    static async Task TestNotice(bool motion)
    {
        Write($"Windows.ClientAreaAnimation={SystemParameters.ClientAreaAnimation}");
        {
            App.Motion = motion;
            bool opened = false, deferred = false, closed = false;
            var w = DesktopNotice.Update(AppUpdates.CurrentVersion, () => opened = true, () => deferred = true);
            w.ShowInTaskbar = w.Topmost = false;
            w.SizeChanged += (_, _) => { w.Left = -3100; w.Top = -3100; };
            w.Closed += (_, _) => closed = true;
            w.Show();
            try
            {
                await Task.Delay(580);
                Assert(Find<UpdateNoticeOutline>(w).Single().IsVisible, $"Обводка видна при Motion={motion}");
                var body = (FrameworkElement)w.Content;
                int width = (int)Math.Ceiling(body.ActualWidth), height = (int)Math.Ceiling(body.ActualHeight);
                int perimeter = 2 * (width + height);
                var pixels = new byte[width * height * 4];
                var elapsed = Stopwatch.StartNew();
                double? last = null;
                double travel = 0;
                int changes = 0, frames = 0;
                const int duration = 8700;
                int target = 0;
                while (elapsed.ElapsedMilliseconds < duration)
                {
                    if (closed) throw new Exception("Уведомление закрылось само.");
                    var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(body);
                    bmp.CopyPixels(pixels, width * 4, 0);
                    var arc = new HashSet<int>();
                    double xCenter = 0, yCenter = 0;
                    for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        if (x >= 5 && x < width - 5 && y >= 5 && y < height - 5) continue;
                        int pos = 4 * (y * width + x);
                        int green = pixels[pos + 1] - pixels[pos + 2];
                        if (green < 28) continue;
                        int p = y < 5 ? x : x >= width - 5 ? width + y :
                            y >= height - 5 ? 2 * width + height - x : perimeter - y;
                        arc.Add(p);
                        double angle = 2 * Math.PI * p / perimeter;
                        xCenter += green * Math.Cos(angle);
                        yCenter += green * Math.Sin(angle);
                    }
                    if (arc.Count < 0.06 * perimeter || arc.Count > .34 * perimeter)
                        throw new Exception($"Длина зелёного участка {arc.Count}/{perimeter}, кадр {frames}.");
                    double current = Math.Atan2(yCenter, xCenter) / (Math.PI * 2);
                    if (last.HasValue)
                    {
                        double step = current - last.Value;
                        step -= Math.Round(step);
                        if (step < -.01) throw new Exception($"Движение против часовой стрелки, кадр {frames}, {elapsed.ElapsedMilliseconds} мс, смещение {step}.");
                        if (step > .002) changes++;
                        travel += step;
                    }
                    last = current;
                    if (!motion && target < 2800)
                    {
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bmp));
                        using var stream = File.Create(Path.Combine(folder, $"frame-{frames:D3}.png"));
                        encoder.Save(stream);
                    }
                    frames++;
                    target += 40;
                    await Task.Delay(Math.Max(1, target - (int)elapsed.ElapsedMilliseconds));
                }
                Write($"Motion={motion} · {frames} кадров, {changes} перемещений, {travel:F3} оборота, {elapsed.ElapsedMilliseconds} мс.");
                Assert(Math.Abs(travel - duration / 2800.0) < .13 && changes > frames * .55,
                    "Зелёный участок идёт по часовой стрелке и продолжает движение после полного оборота");
                var action = Find<Button>(w).Single(b => b.Content?.ToString() == (motion ? "Обновить" : "Позже"));
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert(closed && opened == motion && deferred != motion && !Find<UpdateNoticeOutline>(w).Single().IsVisible,
                    "Кнопка закрывает окно и вызывает только назначенное действие");
            }
            finally { if (!closed) w.Close(); }
        }
        var normal = new DesktopNotice("Проверка", "Обычное уведомление.", DesktopNotice.Accent, () => { });
        Assert(!Find<UpdateNoticeOutline>(normal).Any(), "У обычного сообщения нет обводки обновления");
        normal.Close();
    }
}
