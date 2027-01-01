namespace Tunnelito;

public partial class Workspace
{
    public bool ModernKillSwitchArmed=>Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR")==null&&EngineSession.IsAdmin()&&KillSwitch.Armed;
    public bool ModernKillSwitchBlocked=>ModernKillSwitchArmed&&!session.ProxyRunning;
    public async Task ModernSetKillSwitch(bool enabled)
    {
        if(ModernBusy)throw new InvalidOperationException("Дождись завершения текущей операции.");
        if(!EngineSession.IsAdmin())throw new InvalidOperationException("Для kill switch нужны права администратора.");
        if(Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR")!=null)throw new InvalidOperationException("В изолированной тестовой копии системная защита не изменяется.");
        string core="",tunnel="";int processId=session.ProxyRunning?session.Proxy!.Id:0;
        if(enabled&&session.ProxyRunning)
        {
            tunnel=KillSwitch.Tunnel(session.ActiveRuntimeConfig);
            if(session.ActiveProfile?.Core!="sing-box"||tunnel.Length==0)throw new InvalidOperationException("Для kill switch включи sing-box с TUN.");
            await KillSwitchBootstrap.Prepare(store.Folder,session.ActiveProfile);
            if(!session.ProxyRunning||session.Proxy!.Id!=processId)throw new InvalidOperationException("Подключение изменилось. Повтори включение защиты.");
            core=session.Executable(session.ActiveProfile);
        }
        bool previous=store.Settings.KillSwitchEnabled;store.Settings.KillSwitchEnabled=enabled;
        try{store.Save();}catch{store.Settings.KillSwitchEnabled=previous;throw;}
        try{if(enabled&&core.Length>0)KillSwitch.Arm(core,tunnel);else if(!enabled)KillSwitch.Release();}
        catch{store.Settings.KillSwitchEnabled=previous;store.Save();throw;}
        session.SetKillSwitchPreference(enabled);
        await session.Bypass.GuardChanged(enabled);
        Write(enabled?"Kill switch включён. При сбое VPN прямой выход останется заблокирован.":"Kill switch выключен. Блокировка Tunnelito снята.");
    }
}
