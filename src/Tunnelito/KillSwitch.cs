using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Tunnelito;

public static class KillSwitch
{
    static readonly object Gate=new();
    static string boundCore="",boundTunnel="";
    static ulong boundInterface;
    public static bool Armed {get{lock(Gate){Check(State(out uint active));return active!=0;}}}
    public static void Arm(string core, string tunnel = "")
    {
        lock (Gate)
        {
            // Resolve before touching WFP. A failed alias lookup cannot leave
            // successfully replaced filters with an outdated managed binding.
            ulong current = Interface(tunnel);
            Check(ArmNative(core, tunnel, ""));
            boundCore = core;
            boundTunnel = tunnel;
            boundInterface = current;
        }
    }

    // The emergency command runs in a separate process. Serialize its release
    // with the monitor's final state check and atomic WFP replacement.
    static T WithRecoveryLock<T>(Func<T> operation)
    {
        using var mutex = new Mutex(false, @"Local\Tunnelito.KillSwitch.Recovery");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Не удалось дождаться завершения настройки защиты VPN.");
        }
        catch (AbandonedMutexException) { /* This thread now owns the mutex. */ }
        try { return operation(); }
        finally { mutex.ReleaseMutex(); }
    }

    public static void Release()
    {
        lock (Gate)
        {
            Check(WithRecoveryLock(ReleaseNative));
            boundCore = boundTunnel = "";
            boundInterface = 0;
        }
    }

    static ulong Interface(string alias)
    {
        if (alias.Length == 0) return 0;
        Check(ConvertInterfaceAliasToLuid(alias, out ulong value));
        return value;
    }

    internal static bool RefreshBinding(string core, string tunnel, Func<bool> ready)
    {
        lock (Gate)
        {
            if (core != boundCore || tunnel.Length == 0 || tunnel != boundTunnel) return false;
            ulong current = Interface(tunnel);
            if (current == boundInterface || !ready()) return false;
            return WithRecoveryLock(() =>
            {
                Check(State(out uint count));
                if (!KillSwitchLifecycle.CanRebind(boundInterface, current, count == 0 ? 0UL : Interface(tunnel), count)) return false;
                Check(ArmNative(core, tunnel, ""));
                boundInterface = current;
                return true;
            });
        }
    }

    [DllImport("iphlpapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint ConvertInterfaceAliasToLuid(string alias, out ulong luid);
    public static string Tunnel(string config)
    {
        var tun=(JsonTools.Object(config)["inbounds"] as JsonArray??[]).FirstOrDefault(i=>JsonTools.Text(i?["type"])=="tun"&&JsonTools.Text(i?["auto_route"])=="true");
        return JsonTools.Text(tun?["interface_name"]);
    }
    static void Check(uint error){if(error!=0)throw new Win32Exception(unchecked((int)error),"Не удалось изменить защиту kill switch Windows (0x"+error.ToString("X8")+").");}
    [DllImport("TunnelitoFirewall.dll",EntryPoint="TunnelitoKillSwitchArm",CharSet=CharSet.Unicode,CallingConvention=CallingConvention.Cdecl)]
    static extern uint ArmNative(string core,string tunnel,string test);
    [DllImport("TunnelitoFirewall.dll",EntryPoint="TunnelitoKillSwitchRelease",CallingConvention=CallingConvention.Cdecl)]static extern uint ReleaseNative();
    [DllImport("TunnelitoFirewall.dll",EntryPoint="TunnelitoKillSwitchState",CallingConvention=CallingConvention.Cdecl)]static extern uint State(out uint active);
}
