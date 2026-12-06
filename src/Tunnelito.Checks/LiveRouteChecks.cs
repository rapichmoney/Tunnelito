using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Tunnelito;

static class LiveRouteChecks
{
    public static async Task CheckSavedProfile(string dataFolder)
    {
        var store=new Store(dataFolder);var profile=store.Profiles.Single(p=>p.Id==store.Settings.LastConnectedProfileId);
        string folder=Path.Combine(Path.GetTempPath(),"Tunnelito-live-validate-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string config=RuntimePolicy.Config(profile,store.Settings,ConnectionMode.VpnOnly);
        var watch=Stopwatch.StartNew();using var sets=LiveRouteSets.Create(config,folder,SharedRouting.ForProfile(profile,store.Settings),false);
        string path=Path.Combine(folder,"check.json");File.WriteAllText(path,sets.Config);
        var start=new ProcessStartInfo(store.Settings.Engines.GetValueOrDefault(profile.Core,profile.Executable)){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};foreach(string arg in new[]{"check","-c",path})start.ArgumentList.Add(arg);
        try
        {
            using var process=Process.Start(start)!;var error=process.StandardError.ReadToEndAsync();var output=process.StandardOutput.ReadToEndAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));await process.WaitForExitAsync(timeout.Token);
            if(process.ExitCode!=0)throw new Exception("Saved profile live-set validation failed: "+await error);
            Console.WriteLine($"PASS saved profile with {SharedRouting.ForProfile(profile,store.Settings).Count} rules validates as local sets in {watch.ElapsedMilliseconds} ms; configuration not started");
        }
        finally{File.Delete(path);}
    }
    public static async Task Run(string executable)
    {
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(90));var ct=cancel.Token;
        var direct=new TcpListener(IPAddress.Any,0);direct.Start();int destination=((IPEndPoint)direct.LocalEndpoint).Port;
        var socks=new TcpListener(IPAddress.Loopback,0);socks.Start();int upstream=((IPEndPoint)socks.LocalEndpoint).Port;
        var inboundListener=new TcpListener(IPAddress.Loopback,0);inboundListener.Start();int inbound=((IPEndPoint)inboundListener.LocalEndpoint).Port;inboundListener.Stop();
        var clients=new List<TcpClient>();var tasks=new List<Task>();
        async Task Echo(TcpClient client,string label,bool handshake)
        {
            using(client)
            {
                var stream=client.GetStream();if(handshake)await AcceptSocks(stream,ct);
                var bytes=new byte[1];while(await stream.ReadAsync(bytes,ct)>0)await stream.WriteAsync(Encoding.ASCII.GetBytes(label),ct);
            }
        }
        async Task Serve(TcpListener listener,string label,bool handshake)
        {
            try{while(!ct.IsCancellationRequested){var client=await listener.AcceptTcpClientAsync(ct);lock(clients)clients.Add(client);lock(tasks)tasks.Add(Echo(client,label,handshake));}}
            catch(OperationCanceledException){}
        }
        var servers=new[]{Serve(direct,"D",false),Serve(socks,"P",true)};
        string folder=Path.Combine(Path.GetTempPath(),"Tunnelito-live-routes-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var config=new JsonObject{["log"]=new JsonObject{["level"]="debug"},["inbounds"]=new JsonArray(new JsonObject{["type"]="mixed",["listen"]="127.0.0.1",["listen_port"]=inbound}),["outbounds"]=new JsonArray(new JsonObject{["type"]="direct",["tag"]="direct"},new JsonObject{["type"]="socks",["tag"]="proxy",["server"]="127.0.0.1",["server_port"]=upstream}),["route"]=new JsonObject{["final"]="direct"}};
        var sets=new LiveRouteSets(config.ToJsonString(),folder);var path=Path.Combine(folder,"config.json");File.WriteAllText(path,sets.Config);
        var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};foreach(string arg in new[]{"run","-c",path})start.ArgumentList.Add(arg);
        using var process=new Process{StartInfo=start};var logs=new StringBuilder();process.ErrorDataReceived+=(_,e)=>{lock(logs)logs.AppendLine(e.Data);};process.OutputDataReceived+=(_,e)=>{lock(logs)logs.AppendLine(e.Data);};process.Start();process.BeginErrorReadLine();process.BeginOutputReadLine();
        try
        {
            await Task.Delay(500,ct);if(process.HasExited)throw new Exception(logs.ToString());
            using var retained=await Connect(inbound,destination,ct);if(await Ping(retained,ct)!="D")throw new Exception("Initial direct connection failed");
            LiveRouteSets.Commit(sets.Prepare([new("ip_cidr","127.0.0.1/32","proxy")],false));
            bool applied=false;for(int i=0;i<30;i++){await Task.Delay(100,ct);using var candidate=await Connect(inbound,destination,ct);if(await Ping(candidate,ct)=="P"){applied=true;break;}}
            if(!applied)throw new Exception("Local rule-set did not reload: "+logs);
            if(await Ping(retained,ct)!="D")throw new Exception("Existing connection was interrupted");
            Console.WriteLine("PASS real sing-box changes new connection route without restarting PID "+process.Id);
            Console.WriteLine("PASS established connection keeps transferring during rule-set reload");
            LiveRouteSets.Commit(sets.Prepare([],false));await Task.Delay(1000,ct);using var removed=await Connect(inbound,destination,ct);if(await Ping(removed,ct)!="D")throw new Exception("Removing rule did not restore original route");
            Console.WriteLine("PASS removing rule restores the original route without restarting the core");
            LiveRouteSets.Commit(sets.Prepare([new("ip_cidr","127.0.0.0/8","@direct",true),new("ip_cidr","127.0.0.1/32","proxy")],false));await Task.Delay(1000,ct);
            using var priority=await Connect(inbound,destination,ct);if(await Ping(priority,ct)!="D")throw new Exception("Rule priority changed when grouping by outbound");
            Console.WriteLine("PASS first-match priority is preserved for overlapping routes");
            var store=new Store(Path.Combine(folder,"engine"));store.Settings.Engines["sing-box"]=executable;store.Settings.SharedQuickRoutes=[];store.Settings.RoutingPreset="rules";
            // Reuse the now-free listener port after the isolated raw core exits.
            process.Kill(true);await process.WaitForExitAsync();
            var profile=new Profile{Core="sing-box",Name="Local live fixture",Config=config.ToJsonString(),ProxyUri="http://127.0.0.1:"+inbound,SystemProxy=false};store.Profiles.Add(profile);store.Save();
            var session=new EngineSession(store,_=>{});
            try
            {
                await session.Connect(profile,false);int pid=session.Proxy!.Id;
                using var changed=await Connect(inbound,destination,ct);using var untouched=await Connect(inbound,destination,ct,2);
                if(await Ping(changed,ct)!="D"||await Ping(untouched,ct)!="D")throw new Exception("Fixture initial routing failed");
                store.Settings.SharedQuickRoutes=[new("ip_cidr","127.0.0.1/32","@proxy")];
                int? closed=await session.ApplyLiveRoutes(SharedRouting.Copy(profile));
                if(closed!=1||session.Proxy!.Id!=pid)throw new Exception("Expected exactly one affected connection, same core PID; got "+closed);
                if(await Ping(untouched,ct)!="D")throw new Exception("Unrelated transfer was interrupted");
                using var updated=await Connect(inbound,destination,ct);if(await Ping(updated,ct)!="P")throw new Exception("Reconnected flow did not use new rule");
                Console.WriteLine("PASS EngineSession validates rules, closes only the affected flow, preserves unrelated transfer and PID, and new flow uses proxy");
            }
            finally{await session.StopAll();}
            File.WriteAllText(Path.Combine(folder,"core.log"),logs.ToString());Console.WriteLine("REPORT "+folder);
        }
        finally{if(!process.HasExited){process.Kill(true);await process.WaitForExitAsync();}cancel.Cancel();direct.Stop();socks.Stop();lock(clients)foreach(var client in clients)client.Dispose();}
    }
    static async Task AcceptSocks(NetworkStream stream,CancellationToken ct)
    {
        byte[] head=new byte[2];await stream.ReadExactlyAsync(head,ct);await stream.ReadExactlyAsync(new byte[head[1]],ct);await stream.WriteAsync(new byte[]{5,0},ct);
        byte[] request=new byte[4];await stream.ReadExactlyAsync(request,ct);int count=request[3] switch{1=>4,4=>16,3=>await ReadByte(stream,ct),_=>throw new Exception("Bad SOCKS address")};await stream.ReadExactlyAsync(new byte[count+2],ct);await stream.WriteAsync(new byte[]{5,0,0,1,127,0,0,1,0,0},ct);
    }
    static async Task<int> ReadByte(NetworkStream stream,CancellationToken ct){var b=new byte[1];await stream.ReadExactlyAsync(b,ct);return b[0];}
    static async Task<TcpClient> Connect(int inbound,int target,CancellationToken ct,byte address=1)
    {
        var client=new TcpClient();await client.ConnectAsync(IPAddress.Loopback,inbound,ct);var stream=client.GetStream();await stream.WriteAsync(new byte[]{5,1,0},ct);await stream.ReadExactlyAsync(new byte[2],ct);await stream.WriteAsync(new byte[]{5,1,0,1,127,0,0,address,(byte)(target>>8),(byte)target},ct);var header=new byte[4];await stream.ReadExactlyAsync(header,ct);if(header[1]!=0)throw new Exception("SOCKS connect failed");int n=header[3] switch{1=>4,4=>16,3=>await ReadByte(stream,ct),_=>0};await stream.ReadExactlyAsync(new byte[n+2],ct);return client;
    }
    static async Task<string> Ping(TcpClient client,CancellationToken ct){var stream=client.GetStream();await stream.WriteAsync(new byte[]{65},ct);var b=new byte[1];await stream.ReadExactlyAsync(b,ct);return Encoding.ASCII.GetString(b);}
}
