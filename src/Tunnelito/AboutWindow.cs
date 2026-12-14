using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Tunnelito;

public partial class MainWindow
{
    void AboutUpdatesClick(object sender, RoutedEventArgs e)
    {
        CloseChanges();
        if (legacyUi) OpenUpdates(sender,e);
        else OpenSettingsDetail(6,"Обновления",AboutUpdates,e);
    }

    void OpenAboutFolder(object sender, RoutedEventArgs e)
    {
        var folder=backend.ModernStore.Folder;
        try
        {
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute=true, ArgumentList={ Path.GetFullPath(folder) } });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AboutFolder.Text="Не удалось открыть папку "+folder;
        }
    }
}
