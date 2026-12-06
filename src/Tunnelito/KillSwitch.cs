using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Tunnelito;

public static class KillSwitch
{
    static readonly object Gate=new();
    public static bool Armed {get{lock(Gate){Check(State(out uint active));return active!=0;}}}
    public static void Arm(string core,string tunnel="") {lock(Gate)Check(ArmNative(core,tunnel,""));}
    public static void Release(){lock(Gate)Check(ReleaseNative());}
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
