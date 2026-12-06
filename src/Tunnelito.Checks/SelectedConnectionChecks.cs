using System.Net;
using System.Net.Sockets;
using System.Text;
using Tunnelito;

static class SelectedConnectionChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        string config=$"{{\"experimental\":{{\"clash_api\":{{\"external_controller\":\"127.0.0.1:{port}\",\"secret\":\"fixture-secret\"}}}}}}";
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var requests=new List<string>();
        var server=Task.Run(async()=>
        {
            for(int i=0;i<2;i++)
            {
                using var client=await listener.AcceptTcpClientAsync(cancel.Token);using var stream=client.GetStream();
                using var reader=new StreamReader(stream,Encoding.ASCII,false,1024,true);var lines=new List<string>();
                while(await reader.ReadLineAsync(cancel.Token) is {Length:>0} line)lines.Add(line);
                requests.Add(string.Join("\n",lines));
                byte[] response=Encoding.ASCII.GetBytes($"HTTP/1.1 {(i==0?"204 No Content":"404 Not Found")}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(response,cancel.Token);
            }
        });
        try
        {
            using var monitor=new ConnectionMonitor();
            check(await monitor.Close(config,"selected-one",cancel.Token),"Selected connection is closed through the local core API");
            check(!await monitor.Close(config,"already-ended",cancel.Token),"Connection that already ended is handled without reconnecting the core");
            await server;
            check(requests.Count==2&&requests[0].StartsWith("DELETE /connections/selected-one HTTP/1.1")&&requests[1].StartsWith("DELETE /connections/already-ended HTTP/1.1"),"Only named connection endpoints are closed, never all connections");
            check(requests.All(r=>r.Contains("Authorization: Bearer fixture-secret")),"Connection close preserves local API authentication");
            bool rejected=false;try{await monitor.Close(config,"",cancel.Token);}catch(InvalidOperationException){rejected=true;}
            check(rejected,"Missing connection identity is rejected before sending a request");
        }
        finally{listener.Stop();cancel.Cancel();}
    }
}
