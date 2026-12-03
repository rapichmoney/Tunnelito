using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

if(args.FirstOrDefault()=="check")return 0;
int configIndex=Array.IndexOf(args,"-c");if(configIndex<0)return 2;
var config=JsonNode.Parse(File.ReadAllText(args[configIndex+1]))!;
var inbounds=config["inbounds"]!.AsArray();
int port=inbounds.First(i=>i?["type"]?.ToString()=="mixed")!["listen_port"]!.GetValue<int>();
var listener=new TcpListener(IPAddress.Loopback,port);listener.Start();
Console.WriteLine("INFO fixture: mixed inbound is listening");
if(inbounds.Any(i=>i?["type"]?.ToString()=="tun"))
{
    // Reproduce a late failure after the local proxy already accepted connections.
    // This fixture never creates an adapter or changes Windows routing.
    await Task.Delay(1500);
    Console.Error.WriteLine("FATAL fixture: configure tun interface: Cannot create a file when that file already exists.");
    listener.Stop();return 1;
}
await Task.Delay(Timeout.Infinite);return 0;
