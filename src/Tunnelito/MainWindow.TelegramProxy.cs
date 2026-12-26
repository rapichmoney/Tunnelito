using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Tunnelito;

public partial class MainWindow
{
    const string TelegramProxyRelease = "https://github.com/Flowseal/tg-ws-proxy/releases/tag/v1.12.0";
    const string TelegramProxyHash = "859575CED24C65FADFA189BEF8C75611F3F0A149633E553320434625FA84D67A";

    StackPanel CreateTelegramProxySettings()
    {
        var executable = Path.Combine(UserData.Folder, "components", "telegram-proxy", "1.12.0", "TgWsProxy_windows.exe");
        var panel = new StackPanel();
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,12,0,0) };
        panel.Children.Add(new TextBlock
        {
            Text = "Скачай TgWsProxy_windows.exe с GitHub Flowseal и добавь файл. После запуска открой меню значка TG WS Proxy рядом с часами и выбери «Открыть в Telegram».",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,14)
        });
        var link = new Button { Content = "Скачать у Flowseal", HorizontalAlignment = HorizontalAlignment.Left };
        var select = new Button { Content = "Добавить скачанный файл", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,8,0,0) };
        var launch = new Button { Content = "Запустить прокси", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,8,0,0), IsEnabled = File.Exists(executable) };
        link.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(TelegramProxyRelease) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { status.Text = ProgramJournal.Clean(ex.Message); }
        };
        select.Click += async (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "TG WS Proxy (*.exe)|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            select.IsEnabled = launch.IsEnabled = false;
            try
            {
                var bytes = await File.ReadAllBytesAsync(dialog.FileName, lifetime.Token);
                VerifyTelegramProxy(bytes);
                Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
                var temporary = executable + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllBytesAsync(temporary, bytes, lifetime.Token);
                    File.Move(temporary, executable, overwrite:true);
                }
                finally { File.Delete(temporary); }
                status.Text = "TG WS Proxy 1.12.0 добавлен. Теперь можно запустить прокси.";
            }
            catch (Exception ex) { status.Text = ProgramJournal.Clean(ex.Message); }
            finally { select.IsEnabled = true; launch.IsEnabled = File.Exists(executable); }
        };
        launch.Click += async (_, _) =>
        {
            launch.IsEnabled = select.IsEnabled = false;
            try
            {
                VerifyTelegramProxy(await File.ReadAllBytesAsync(executable, lifetime.Token));
                lifetime.Token.ThrowIfCancellationRequested();
                Process.Start(new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = true })?.Dispose();
                status.Text = "Для подключения и остановки прокси используй меню TG WS Proxy рядом с часами.";
            }
            catch (Exception ex) { status.Text = ProgramJournal.Clean(ex.Message); }
            finally { launch.IsEnabled = select.IsEnabled = true; }
        };
        panel.Children.Add(link);
        panel.Children.Add(select);
        panel.Children.Add(launch);
        panel.Children.Add(status);
        return panel;
    }

    static void VerifyTelegramProxy(byte[] bytes)
    {
        if (bytes.Length != 21843941 || Convert.ToHexString(SHA256.HashData(bytes)) != TelegramProxyHash)
            throw new InvalidDataException("Выбери TgWsProxy_windows.exe из релиза Flowseal 1.12.0. Контрольная сумма файла отличается.");
    }
}
