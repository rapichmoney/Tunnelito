using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Tunnelito;

public partial class MainWindow
{
    void InitializeWindowClipboard()
    {
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste,PasteClipboardCommand,(_,e)=>
        {
            if(Keyboard.FocusedElement is TextBoxBase or PasswordBox)return;
            e.CanExecute=!rulesDialogOpen&&!backend.ModernBusy;e.Handled=true;
        }));
    }
    void PasteClipboardCommand(object sender,ExecutedRoutedEventArgs e){e.Handled=true;PasteFromClipboard(sender,e);}
    bool welcomePasting;
    async void PasteFromClipboard(object sender,RoutedEventArgs e)
    {
        if(welcomePasting)return;
        if(OrbitWelcome.IsVisible)
        {
            await PasteWelcome();
            return;
        }
        if(rulesDialogOpen||backend.ModernBusy){Toast("Сначала заверши текущую настройку.");return;}
        WakeQuietMode();
        try
        {
            var clipboard=await ClipboardContent.Read();
            if(clipboard.Files.Length>0){HandleWindowDrop(new(clipboard.Files,""));return;}
            if(clipboard.Image!=null && !ClientLinks.Wrapped(clipboard.Text.Trim())){await AcceptQrImage(clipboard.Image);return;}
            if(string.IsNullOrWhiteSpace(clipboard.Text)){Toast("В буфере нет ссылки, конфигурации или QR-кода.");return;}
            string text=clipboard.Text.Trim();
            if(ClientLinks.Wrapped(text)){await AcceptQrText(text);return;}
            if(currentPage==2&&(text.Contains("Tunnelito.DomainRules",StringComparison.Ordinal)||text.StartsWith("[vpn]")||text.StartsWith("[direct]")||text.StartsWith("[zapret]")||!text.StartsWith('{')&&!text.StartsWith('[')&&DomainRuleTransfer.Parse(text).Entries.Count>1)){OpenDomainBatch(text);return;}
            if(legacyUi&&currentPage!=1&&BrowserAddressDrag.Normalize(text) is string address){HandleWindowDrop(new([],address));return;}
            await AcceptQrText(text);
        }
        catch(Exception ex){Toast(ProgramJournal.Clean(ex.Message));}
    }

    async Task PasteWelcome()
    {
        if(rulesDialogOpen||backend.ModernBusy){WelcomeHint.Text="Дождись завершения текущей операции.";return;}
        welcomePasting=true;
        WelcomePaste.IsEnabled=false;
        WelcomeHint.Text="Читаю буфер обмена…";
        try
        {
            var clipboard=await ClipboardContent.Read(preferText:true);
            var text=clipboard.Text.Trim();
            if(text.Length==0 && clipboard.Files.Length==0 && clipboard.Image==null)
            {
                WelcomeHint.Text="Буфер обмена пуст. Скопируй ссылку на подписку и нажми кнопку ещё раз.";
                return;
            }
            WelcomeHint.Text="Проверяю данные…";
            if(clipboard.Files.Length>0)HandleWindowDrop(new(clipboard.Files,""));
            else if(text.Length>0)
            {
                if(Subscriptions.IsInput(text))WelcomeHint.Text="Загружаю список серверов…";
                await AcceptQrText(text,reportError:true);
            }
            else await AcceptQrImage(clipboard.Image!);
            WelcomeHint.Text="Скопируй ссылку у своего VPN-провайдера или открой файл с настройками.";
        }
        catch(ClientLinks.Invalid ex){WelcomeHint.Text=ex.Message;}
        catch(OperationCanceledException){WelcomeHint.Text="Загрузка прервана. Попробуй ещё раз.";}
        catch(System.Net.Http.HttpRequestException){WelcomeHint.Text="Не удалось загрузить подписку. Проверь подключение к интернету и повтори попытку.";}
        catch(System.Runtime.InteropServices.ExternalException){WelcomeHint.Text="Не удалось прочитать буфер обмена. Скопируй ссылку ещё раз.";}
        catch(Exception){WelcomeHint.Text="Не удалось добавить подключение. Проверь ссылку или открой файл с настройками.";}
        finally{WelcomePaste.IsEnabled=true;welcomePasting=false;}
    }
}
