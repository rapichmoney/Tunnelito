using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tunnelito;

if(args.FirstOrDefault()=="--direct")
{
    var network=DirectNetwork.Interface();
    long ms=await Diagnostics.DirectTcp(args[1],int.Parse(args[2]));
    Console.WriteLine($"PASS direct TCP through {network.Name}: {ms} ms");return;
}
int count=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);count++;}
string root=Path.Combine(Path.GetTempPath(),"Tunnelito-lifecycle-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
string old=Path.Combine(root,LegacyCompatibility.Name);Directory.CreateDirectory(old);
string id=Guid.NewGuid().ToString("N"),secret="synthetic-test-secret";
File.WriteAllText(Path.Combine(old,"profiles.json"),JsonSerializer.Serialize(new[]{new{Id=id,Password=secret,Executable=Path.Combine(old,"components","core.exe")}}));
File.WriteAllText(Path.Combine(old,"settings.json"),JsonSerializer.Serialize(new{LastConnectedProfileId=id,WindowsStartup=true,SubscriptionInstallationId="stable-fixture",Engines=new Dictionary<string,string>{{"sing-box",Path.Combine(old,"components","core.exe")}}}));
Directory.CreateDirectory(Path.Combine(old,"https-inspection"));File.WriteAllBytes(Path.Combine(old,"https-inspection","authority.dpapi"),[1,2,3]);
Check(UserData.Migrate(root),"Legacy data migrates once");
string target=Path.Combine(root,"Tunnelito");
var profiles=JsonNode.Parse(File.ReadAllText(Path.Combine(target,"profiles.json")))!;
var settings=JsonNode.Parse(File.ReadAllText(Path.Combine(target,"settings.json")))!;
Check(!Directory.Exists(old)&&profiles[0]!["Id"]!.GetValue<string>()==id&&profiles[0]!["Password"]!.GetValue<string>()==secret,"Profile IDs and secrets survive directory migration");
Check(profiles[0]!["Executable"]!.GetValue<string>().StartsWith(target)&&settings["Engines"]!["sing-box"]!.GetValue<string>().StartsWith(target),"Both nested and profile core paths move to the new data directory");
Check(settings["LastConnectedProfileId"]!.GetValue<string>()==id&&settings["WindowsStartup"]!.GetValue<bool>()&&settings["SubscriptionInstallationId"]!.GetValue<string>()=="stable-fixture","Selected server, startup and installation ID are preserved");
Check(File.ReadAllBytes(Path.Combine(target,"https-inspection","authority.dpapi")).SequenceEqual(new byte[]{1,2,3}),"HTTPS authority survives byte for byte");
Check(Directory.EnumerateFiles(Path.Combine(root,"Tunnelito-migration-backups"),"profiles.json",SearchOption.AllDirectories).Count()==1,"Original profiles are backed up before migration");
Check(!UserData.Migrate(root),"Repeat migration is a no-op");
string mergeRoot=Path.Combine(root,"merge");string legacyMerge=Path.Combine(mergeRoot,LegacyCompatibility.Name);string currentMerge=Path.Combine(mergeRoot,"Tunnelito");Directory.CreateDirectory(legacyMerge);Directory.CreateDirectory(currentMerge);
File.WriteAllText(Path.Combine(legacyMerge,"profiles.json"),"[{\"Id\":\"old\",\"Name\":\"Original server\"}]");File.WriteAllText(Path.Combine(currentMerge,"profiles.json"),"[{\"Id\":\"new\",\"Name\":\"Added after install\"}]");
File.WriteAllText(Path.Combine(legacyMerge,"settings.json"),"{\"LastConnectedProfileId\":\"old\",\"SubscriptionInstallationId\":\"original-hwid\",\"SharedQuickRoutes\":[{\"Kind\":\"domain\",\"Value\":\"old.example\"}],\"Subscriptions\":[{\"Id\":\"original\"}]}");
File.WriteAllText(Path.Combine(currentMerge,"settings.json"),"{\"LastConnectedProfileId\":\"new\",\"SubscriptionInstallationId\":\"new-hwid\",\"SharedQuickRoutes\":[{\"Kind\":\"domain\",\"Value\":\"new.example\"}],\"Subscriptions\":[{\"Id\":\"new\"}]}");
File.WriteAllText(Path.Combine(currentMerge,"update-resume.json"),"{\"Token\":\"current-installer-token\",\"ProfileId\":\"new\",\"Vpn\":true,\"Draft\":{\"SharedTun\":\"False\"}}");
Check(UserData.Migrate(mergeRoot),"Existing destination is merged instead of silently abandoning migration");
var mergedProfiles=JsonNode.Parse(File.ReadAllText(Path.Combine(currentMerge,"profiles.json")))!.AsArray();var mergedSettings=JsonTools.Object(File.ReadAllText(Path.Combine(currentMerge,"settings.json")));
Check(mergedProfiles.Count==2&&mergedSettings["LastConnectedProfileId"]!.ToString()=="old"&&mergedSettings["SubscriptionInstallationId"]!.ToString()=="original-hwid","Merge keeps new profiles, the original selected server and provider identity");
Check(mergedSettings["Subscriptions"]!.AsArray().Count==2&&mergedSettings["SharedQuickRoutes"]!.AsArray().Count==2,"Merge retains both sets of subscriptions and routing rules");
Check(Directory.EnumerateDirectories(Path.Combine(mergeRoot,"Tunnelito-migration-backups"),"current-data",SearchOption.AllDirectories).Count()==1,"Existing destination is backed up as a whole before merging");
var mergedResume=JsonTools.Object(File.ReadAllText(Path.Combine(currentMerge,"update-resume.json")));
Check(mergedResume["Token"]!.ToString()=="current-installer-token"&&mergedResume["ProfileId"]!.ToString()=="old","Merge preserves the installer's resume token while restoring the original server");
Check(mergedResume["Draft"]!.AsObject().Count==0,"A different profile's draft cannot overwrite the restored connection UI");
string bootstrapRoot=Path.Combine(root,"bootstrap");Directory.CreateDirectory(Path.Combine(bootstrapRoot,LegacyCompatibility.Name));Directory.CreateDirectory(Path.Combine(bootstrapRoot,"Tunnelito","logs"));File.WriteAllText(Path.Combine(bootstrapRoot,LegacyCompatibility.Name,"profiles.json"),"[]");
Check(UserData.Migrate(bootstrapRoot)&&File.Exists(Path.Combine(bootstrapRoot,"Tunnelito","profiles.json")),"A logs-only destination created by a utility process cannot block migration");
var shared=QrShare.Create(null,new Preferences{Connection=new(true,true,37418)},true).Encode();
var oldQr=shared.Replace("tunnelito-share-v1:",LegacyCompatibility.Name.ToLowerInvariant()+"-share-v1:");
Check(QrShare.IsInput(oldQr)&&QrShare.Decode(oldQr).Settings!.Connection!.Tun,"Previously exported QR packages still import");
var chunks=QrParts.Split(new string('x',2000));var assembler=new QrParts();string? joined=null;
foreach(var chunk in chunks)joined=assembler.Accept(chunk.Replace("tunnelito-qr-v1:",LegacyCompatibility.Name.ToLowerInvariant()+"-qr-v1:")).Text;
Check(joined==new string('x',2000),"Legacy multipart QR packets remain readable");
var noTunnel=TunRuntime.Configure("{\"inbounds\":[{\"type\":\"tun\",\"address\":[\"172.30.0.1/30\"]}]}",[]);
Check(JsonTools.Text(JsonTools.Object(noTunnel)["inbounds"]![0]!["interface_name"]).StartsWith("Tunnelito-"),"Generated Windows TUN interface uses the new name");
string bad=Path.Combine(root,"bad");Directory.CreateDirectory(Path.Combine(bad,LegacyCompatibility.Name));File.WriteAllText(Path.Combine(bad,LegacyCompatibility.Name,"profiles.json"),"{");
try{UserData.Migrate(bad);throw new Exception("Invalid JSON accepted");}catch(JsonException){Check(Directory.Exists(Path.Combine(bad,LegacyCompatibility.Name))&&!Directory.Exists(Path.Combine(bad,"Tunnelito")),"Corrupt input does not move or overwrite user data");}
string core=args.FirstOrDefault()??Environment.GetEnvironmentVariable("TUNNELITO_TEST_SING_BOX")??throw new Exception("Pass sing-box.exe for real lifecycle tests");
var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
var store=new Store(Path.Combine(root,"session"));store.Settings.Engines["sing-box"]=core;store.Settings.Connection=new(false,false,port);store.Settings.SharedQuickRoutes=[];
var profile=new Profile{Name="Synthetic lifecycle",ProxyUri="http://127.0.0.1:"+port,LocalPort=port,SystemProxy=false,Config=$"{{\"log\":{{\"level\":\"error\"}},\"inbounds\":[{{\"type\":\"mixed\",\"listen\":\"127.0.0.1\",\"listen_port\":{port}}}],\"outbounds\":[{{\"type\":\"selector\",\"tag\":\"proxy\",\"outbounds\":[\"direct\"]}},{{\"type\":\"direct\",\"tag\":\"direct\"}}]}}"};store.Profiles.Add(profile);store.Save();
var session=new EngineSession(store,Console.WriteLine);
try
{
    await session.Connect(profile,false);int original=session.Proxy!.Id;
    var invalid=SharedRouting.Copy(profile);var invalidJson=JsonTools.Object(invalid.Config);invalidJson["outbounds"]!.AsArray().Add(new JsonObject{["type"]="unsupported-fixture"});invalid.Config=invalidJson.ToJsonString();
    bool rejected=false;try{await session.Reconfigure(invalid);}catch(InvalidOperationException){rejected=true;}
    Check(rejected&&session.ProxyRunning&&session.Proxy!.Id==original,"Rejected rules leave the original core running without a reconnect");
    using var occupied=new TcpListener(IPAddress.Loopback,0);occupied.Start();int blocked=((IPEndPoint)occupied.LocalEndpoint).Port;
    var startupFailure=SharedRouting.Copy(profile);var failureJson=JsonTools.Object(startupFailure.Config);failureJson["inbounds"]!.AsArray().Add(new JsonObject{["type"]="mixed",["tag"]="occupied",["listen"]="127.0.0.1",["listen_port"]=blocked});startupFailure.Config=failureJson.ToJsonString();
    rejected=false;try{await session.Reconfigure(startupFailure);}catch(InvalidOperationException){rejected=true;}
    Check(rejected&&session.ProxyRunning&&session.ActiveProfile!.Id==profile.Id,"Startup failure rolls back to the same previous server");
    Check(!session.ActiveRuntimeConfig.Contains("occupied"),"Rollback uses the last working profile rather than failed rules");
    var valid=SharedRouting.Copy(profile);valid.QuickRoutes=[new("domain","example.invalid","@direct",true)];await session.Reconfigure(valid);
    Check(session.ProxyRunning&&session.ActiveProfile!.Id==profile.Id,"Valid rules reconfigure the same server");
    await session.StopAll();Check(!session.ProxyRunning&&!session.Busy,"Stopping clears the session and operation lock");
    await session.Connect(profile,false);Check(session.ProxyRunning,"The same server reconnects after stopping");
}
finally{await session.StopAll();}
Console.WriteLine($"COMPLETE: {count} migration/lifecycle checks passed.");
