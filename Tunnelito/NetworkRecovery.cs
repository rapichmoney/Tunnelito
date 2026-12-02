using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Tunnelito;
public static class NetworkRecovery
{
    [DllImport("dnsapi.dll")]static extern bool DnsFlushResolverCache();
    public static void FlushDns(){if(OperatingSystem.IsWindows())DnsFlushResolverCache();}
    public static void StartGuard()
    {
        if(Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR")!=null)return;
        using var owner=Process.GetCurrentProcess();
        var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in new[]{"--network-guard",Environment.ProcessId.ToString(),owner.StartTime.ToUniversalTime().Ticks.ToString()})start.ArgumentList.Add(arg);
        Process.Start(start)?.Dispose();
    }
    public static async Task Guard(string[] args)
    {
        if(args.Length!=3||!int.TryParse(args[1],out int id)||!long.TryParse(args[2],out long ticks))return;
        try
        {
            using var owner=Process.GetProcessById(id);
            if(owner.StartTime.ToUniversalTime().Ticks!=ticks||owner.MainModule?.FileName!=Environment.ProcessPath)return;
            await owner.WaitForExitAsync();
            new ProxyLease(UserData.DefaultFolder).RestoreForOwner(id);FlushDns();
        }
        catch(Exception ex)when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or System.IO.IOException){ }
    }
}
