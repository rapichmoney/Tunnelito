using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Diagnostics;

static class Program
{
    [DllImport("TunnelitoFirewall.dll",EntryPoint="TunnelitoKillSwitchArm",CharSet=CharSet.Unicode,CallingConvention=CallingConvention.Cdecl)]static extern uint Arm(string core,string tunnel,string test);
    [DllImport("TunnelitoFirewall.dll",EntryPoint="TunnelitoKillSwitchRelease",CallingConvention=CallingConvention.Cdecl)]static extern uint Release();
    [DllImport("TunnelitoFirewall.dll",EntryPoint="TunnelitoKillSwitchState",CallingConvention=CallingConvention.Cdecl)]static extern uint State(out uint count);
    static void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
    static void Native(uint value){if(value!=0)throw new Exception("WFP 0x"+value.ToString("X8"));}
    [DllImport("TunnelitoFirewall.dll",EntryPoint="TunnelitoKillSwitchTestUdpDrops",CallingConvention=CallingConvention.Cdecl)]static extern uint UdpDrops(out uint count);
    static async Task<bool> Internet(bool physical=true)
    {
        using var client=new TcpClient(AddressFamily.InterNetwork);client.Client.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);if(physical){var n=Tunnelito.DirectNetwork.Interface();var prop=n.GetIPProperties();client.Client.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31,IPAddress.HostToNetworkOrder(prop.GetIPv4Properties().Index));client.Client.Bind(new IPEndPoint(prop.UnicastAddresses.First(a=>a.Address.AddressFamily==AddressFamily.InterNetwork).Address,0));}using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try{await client.ConnectAsync(IPAddress.Parse("1.1.1.1"),443,timeout.Token);return true;}catch(SocketException ex)when(ex.SocketErrorCode==SocketError.AccessDenied){return false;}
    }
    static async Task<int> Main(string[] args)
    {
        if(args.FirstOrDefault()=="--probe")return await Internet()?0:2;
        string report=args.FirstOrDefault()??Path.Combine(Path.GetTempPath(),"Tunnelito-kill-test.log");
        using var output=new StreamWriter(report){AutoFlush=true};Console.SetOut(output);Console.SetError(output);
        bool armed=false;
        try
        {
            Check(await Internet(),"Baseline TCP works before isolated WFP test");
            string executable=Environment.ProcessPath!;Console.WriteLine("Executable: "+executable);Native(Arm(executable,"",executable));armed=true;await Task.Delay(1000);
            Native(State(out uint count));Check(count==2,"IPv4 and IPv6 block filters are installed atomically for this test executable only");
            Check(!await Internet(),"Simulated tunnel loss blocks external TCP with WSAEACCES");
            using(var udp=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp))
            {
                Tunnelito.DirectNetwork.Bind(udp,Tunnelito.DirectNetwork.Interface());bool blocked=false;
                try{await udp.SendToAsync(new byte[]{0},new IPEndPoint(IPAddress.Parse("192.0.2.1"),9));}catch(SocketException ex)when(ex.SocketErrorCode==SocketError.AccessDenied){blocked=true;}
                await Task.Delay(600);Native(UdpDrops(out uint drops));Check(blocked||drops>0,"Physical UDP is blocked by the test WFP filter");
            }
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();using(var local=new TcpClient()){await local.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port);using var accepted=await listener.AcceptTcpClientAsync();Check(local.Connected,"Localhost remains available while kill switch is active");}listener.Stop();
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute=false, CreateNoWindow=true };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("$ErrorActionPreference='Stop'; $c=New-Object Net.Sockets.TcpClient; try { if (!$c.ConnectAsync('1.1.1.1',443).Wait(5000) -or !$c.Connected) {exit 2} } catch {exit 1} finally {$c.Dispose()}; exit 0");
            using (var other = Process.Start(start)!)
            {
                await other.WaitForExitAsync();
                Check(other.ExitCode==0,"Unrelated processes retain internet during isolated test");
            }
            var tun=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.OperationalStatus==OperationalStatus.Up&&n.Description.Contains("tun",StringComparison.OrdinalIgnoreCase));
            if(tun!=null){Native(Arm(executable,tun.Name,executable));Check(await Internet(false),"Traffic through active TUN remains allowed");Native(Arm(executable,"",executable));Check(!await Internet(),"Removing allowed TUN returns to fail-closed state");}
            Native(Release());armed=false;Check(await Internet(),"Explicit release restores connectivity");Console.WriteLine("COMPLETE kill switch isolated tests passed");return 0;
        }
        catch(Exception ex){Console.WriteLine(ex);return 1;}
        finally{if(armed){try{Native(Release());Console.WriteLine("Cleanup: isolated test filters removed");}catch(Exception ex){Console.WriteLine(ex);}}}
    }
}
