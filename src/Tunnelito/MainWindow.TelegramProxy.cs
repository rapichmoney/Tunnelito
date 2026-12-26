using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Net.Http;

namespace Tunnelito;

public partial class MainWindow
{
    const int TelegramProxySize = 21843941;
    const string TelegramProxyDownload = "https://github.com/Flowseal/tg-ws-proxy/releases/download/v1.12.0/TgWsProxy_windows.exe";
    const string TelegramProxyHash = "859575CED24C65FADFA189BEF8C75611F3F0A149633E553320434625FA84D67A";

    StackPanel CreateTelegramProxySettings()
    {
        var executable = Path.Combine(UserData.Folder, "components", "telegram-proxy", "1.12.0", "TgWsProxy_windows.exe");
        var panel = new StackPanel();
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,12,0,0) };
        panel.Children.Add(new TextBlock
        {
            Text = "При первом запуске Tunnelito скачает TG WS Proxy с GitHub Flowseal. Чтобы подключить Telegram Desktop, выбери «Открыть в Telegram» в меню значка TG WS Proxy рядом с часами.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,14)
        });
        var launch = new Button { Content = "Запустить прокси", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,8,0,0) };
        launch.Click += async (_, _) =>
        {
            launch.IsEnabled = false;
            try
            {
                if (!File.Exists(executable))
                {
                    status.Text = "Скачиваю TG WS Proxy…";
                    await DownloadTelegramProxy(executable, lifetime.Token);
                }
                VerifyTelegramProxy(await File.ReadAllBytesAsync(executable, lifetime.Token));
                lifetime.Token.ThrowIfCancellationRequested();
                Process.Start(new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = true })?.Dispose();
                status.Text = "Для подключения и остановки прокси используй меню TG WS Proxy рядом с часами.";
            }
            catch (Exception ex) { status.Text = ProgramJournal.Clean(ex.Message); }
            finally { launch.IsEnabled = true; }
        };
        panel.Children.Add(launch);
        panel.Children.Add(status);
        return panel;
    }

    static async Task DownloadTelegramProxy(string executable, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        using var client = new HttpClient();
        using var response = await client.GetAsync(TelegramProxyDownload, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var bytes = new byte[TelegramProxySize];
        await stream.ReadExactlyAsync(bytes, timeout.Token);
        if (await stream.ReadAsync(new byte[1], timeout.Token) != 0)
            throw new InvalidDataException("Скачанный файл превышает ожидаемый размер.");
        VerifyTelegramProxy(bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        var temporary = executable + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, timeout.Token);
            File.Move(temporary, executable, overwrite:true);
        }
        finally { File.Delete(temporary); }
    }

    static void VerifyTelegramProxy(byte[] bytes)
    {
        if (bytes.Length != TelegramProxySize || Convert.ToHexString(SHA256.HashData(bytes)) != TelegramProxyHash)
            throw new InvalidDataException("Контрольная сумма TG WS Proxy не совпала с официальной сборкой Flowseal.");
    }
}
