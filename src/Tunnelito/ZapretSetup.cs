using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace Tunnelito;

public static class ZapretSetup
{
    public static Strategy[] Candidates(IEnumerable<Strategy> source,string current) =>
        source.OrderByDescending(s=>s.Arguments.Trim()==current.Trim())
            .DistinctBy(s=>s.Arguments.Trim()).ToArray();

    public static async Task<Strategy> Select(Strategy[] choices, Func<Strategy,Task<bool>> test,
        Action<string> progress,CancellationToken cancel)
    {
        for(int i=0;i<choices.Length;i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress($"Проверяю вариант {i+1} из {choices.Length}…");
            bool passed=await test(choices[i]);
            cancel.ThrowIfCancellationRequested();
            if(passed)return choices[i];
        }
        throw new InvalidOperationException("Подходящий вариант не найден. Попробуй позже или выбери стратегию вручную.");
    }

    internal static async Task<bool> CheckSites(bool includeYoutube,CancellationToken cancel)
    {
        using var handler=DirectNetwork.Handler(DirectNetwork.Interface());
        handler.UseCookies=false;
        using var client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(5)};
        foreach(var host in includeYoutube ? new[]{"discord.com","www.youtube.com"} : new[]{"discord.com"})
        {
            try
            {
                using var response=await client.GetAsync("https://"+host+"/robots.txt",HttpCompletionOption.ResponseHeadersRead,cancel);
                if(response.StatusCode==HttpStatusCode.TooManyRequests)
                    throw new InvalidOperationException("Сервис ограничил частоту проверок. Повтори позже.");
                if(response.StatusCode!=HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType!="text/plain")return false;
            }
            catch(HttpRequestException){return false;}
            catch(OperationCanceledException) when(!cancel.IsCancellationRequested){return false;}
        }
        return true;
    }
}

public sealed partial class EngineSession
{
    internal async Task<Strategy> SetupZapret(Action<string> progress,CancellationToken cancel)
    {
        if(busy)throw new InvalidOperationException("Дождись завершения текущей операции.");
        if(!IsAdmin())throw new InvalidOperationException("Для запуска zapret нужны права администратора.");
        foreach(var name in new[]{"winws","winws2"})
            foreach(var process in Process.GetProcessesByName(name))
                using(process)if(process.Id!=Zapret?.Id)throw new InvalidOperationException("Закрой другую копию zapret и повтори настройку.");

        var p=store.Settings;
        if(ProxyRunning && p.KillSwitchEnabled)
            throw new InvalidOperationException("Защита при обрыве VPN ограничивает прямую проверку. Запусти автонастройку при выключенном VPN.");
        var choices=ZapretSetup.Candidates(FlowsealStrategies.Load(p.ZapretExe),p.ZapretArgs);
        var wasRunning=ZapretRunning;
        var hadVpn=ProxyRunning;
        var mode=RuntimePolicy.Mode(hadVpn,true);
        var routes=RuntimePolicy.ZapretRoutes(ActiveProfile,p,mode);
        bool youtube=!RuntimePolicy.Settings(p,mode).ZapretDiscordOnly || mode==ConnectionMode.ZapretOnly && p.ConditionalRouting;
        var oldArgs=p.ZapretArgs;
        var oldList=p.StrategyList;
        var oldAuto=p.AutoZapret;
        var previous=ActiveZapretArguments;
        var previousExe=activeSettings?.ZapretExe ?? p.ZapretExe;
        bool saved=false;
        busy=true;
        try
        {
            Changed?.Invoke();
            if(wasRunning)await StopAuditZapret();
            var winner=await ZapretSetup.Select(choices,async strategy=>
            {
                if(ProxyRunning!=hadVpn)throw new InvalidOperationException("Состояние VPN изменилось. Повтори настройку.");
                try { await StartZapretCore(p,mode,strategy.Arguments,routes); }
                catch(InvalidOperationException ex) when(Zapret!=null && !ZapretRunning)
                {
                    log(ex.Message);
                    await StopAuditZapret();
                    return false;
                }
                bool passed=await ZapretSetup.CheckSites(youtube,cancel) && ZapretRunning;
                if(!passed)await StopAuditZapret();
                return passed;
            },progress,cancel);
            if(ProxyRunning!=hadVpn)throw new InvalidOperationException("Состояние VPN изменилось. Повтори настройку.");
            progress("Сохраняю настройки и включаю zapret…");
            if(!wasRunning)await StopAuditZapret();
            p.ZapretArgs=winner.Arguments;
            if(string.IsNullOrWhiteSpace(oldList) || oldList.Trim()==ZapretAudit.DefaultStrategies.Trim())
                p.StrategyList=FlowsealStrategies.Format(choices);
            p.AutoZapret=false;
            store.Save();
            saved=true;
            if(!wasRunning)
            {
                busy=false;
                await StartZapret();
            }
            if(!ZapretRunning)throw new InvalidOperationException("zapret остановился при запуске.");
            if(activeSettings!=null)activeSettings.ZapretArgs=winner.Arguments;
            return winner;
        }
        catch
        {
            p.ZapretArgs=oldArgs;p.StrategyList=oldList;p.AutoZapret=oldAuto;
            try
            {
                if(busy)await StopAuditZapret();
                if(wasRunning && !ZapretRunning && ProxyRunning==hadVpn)
                {
                    var restored=Create(previousExe,previous,"zapret");
                    Zapret=restored;Start(restored);ActiveZapretArguments=previous;
                    await Task.Delay(500);
                    if(restored.HasExited)throw new InvalidOperationException("Не удалось вернуть предыдущий запуск zapret.");
                    _=Observe(restored,true);
                }
            }
            finally { if(saved)store.Save(); }
            throw;
        }
        finally { busy=false;Changed?.Invoke(); }
    }
}

public partial class Workspace
{
    public void CancelZapretSetup()=>automationCancel.Cancel();
    public async Task<string> ModernSetupZapret(Action<string> progress)
    {
        if(ModernBusy || updatesBusy || HasChanges())throw new InvalidOperationException("Сохрани изменения профиля и дождись завершения текущей операции.");
        CancelWindowsStartup();
        string result="";
        await Automatic(async token=>
        {
            var selected=await session.SetupZapret(progress,token);
            ZapretArgs.Text=store.Settings.ZapretArgs;
            StrategyList.Text=store.Settings.StrategyList;
            AutoZapret.IsChecked=false;
            result="Готово. Стратегия "+selected.Name.Replace("Flowseal / ","")+" сохранена.";
        },allowVpn:true);
        return result;
    }
}
