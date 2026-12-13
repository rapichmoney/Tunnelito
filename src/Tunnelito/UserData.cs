using System.IO;
using System.Text.Json.Nodes;

namespace Tunnelito;

// Old identifiers are confined to migration/upgrade compatibility.
public static class LegacyCompatibility
{
    public const string Name="RelayDesk";
    public const string InstallerId="RelayDesk-Desktop-A7B02E29-4D16-47F0-B8F3-3B829E1F024D";
}
public static class UserData
{
    public static string DefaultFolder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Tunnelito");
    public static string Folder=>Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR")??DefaultFolder;
    public static string CertificateFolder
    {
        get{var old=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),LegacyCompatibility.Name);return File.Exists(Path.Combine(old,"profiles.json"))&&!File.Exists(Path.Combine(DefaultFolder,"migration-complete.json"))?old:DefaultFolder;}
    }
    public static void EnsureMigrated()
    {
        using var mutex=new Mutex(false,@"Local\Tunnelito.Migration."+System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);
        try{try{mutex.WaitOne();}catch(AbandonedMutexException){}Migrate(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));}finally{mutex.ReleaseMutex();}
    }
    // Read each side independently. An explicitly empty shared list must not revive deleted profile rules.
    static JsonArray ProjectProfileRoutes(string folder)
    {
        var store = new Store(folder);
        SharedRouting.Migrate(store);
        return System.Text.Json.JsonSerializer.SerializeToNode(store.Settings.SharedQuickRoutes)!.AsArray();
    }
    public static bool Migrate(string localRoot)
    {
        string old=Path.Combine(localRoot,LegacyCompatibility.Name),target=Path.Combine(localRoot,"Tunnelito");
        if(!Directory.Exists(old)||File.Exists(Path.Combine(target,"migration-complete.json")))return false;
        if(Directory.Exists(target)&&!File.Exists(Path.Combine(old,"profiles.json")))return false;
        if((File.GetAttributes(old)&FileAttributes.ReparsePoint)!=0)throw new IOException("Каталог прежних данных является ссылкой. Автоматический перенос остановлен.");
        if(Directory.Exists(target)&&(File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)throw new IOException("Новый каталог данных является ссылкой. Автоматический перенос остановлен.");
        string backup=Path.Combine(localRoot,"Tunnelito-migration-backups",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(backup);
        foreach(string path in Directory.EnumerateFiles(old,"*.json"))
        {var text=File.ReadAllText(path);_ = JsonNode.Parse(text);File.Copy(path,Path.Combine(backup,Path.GetFileName(path)));}
        JsonArray? addedProfiles=null;JsonObject? addedSettings=null;JsonObject? addedResume=null;
        JsonArray? legacyProfileRoutes = null;
        string currentBackup=Path.Combine(backup,"current-data");
        if(Directory.Exists(target))
        {
            if(File.Exists(Path.Combine(target,"profiles.json")))addedProfiles=JsonNode.Parse(File.ReadAllText(Path.Combine(target,"profiles.json"))) as JsonArray??throw new IOException("В новом каталоге повреждён список профилей.");
            if(File.Exists(Path.Combine(target,"settings.json")))addedSettings=JsonNode.Parse(File.ReadAllText(Path.Combine(target,"settings.json"))) as JsonObject??throw new IOException("В новом каталоге повреждены настройки.");
            if(File.Exists(Path.Combine(target,"update-resume.json")))addedResume=JsonNode.Parse(File.ReadAllText(Path.Combine(target,"update-resume.json"))) as JsonObject;
            // With mixed generations of data, the first non-null shared list would otherwise
            // suppress the other side's profile rules when ModernPrepareData runs.
            var oldSettingsPath = Path.Combine(old, "settings.json");
            var oldShared = File.Exists(oldSettingsPath)
                ? JsonNode.Parse(File.ReadAllText(oldSettingsPath))?["SharedQuickRoutes"] : null;
            if (oldShared == null && addedSettings?["SharedQuickRoutes"] is JsonArray)
                legacyProfileRoutes = ProjectProfileRoutes(old);
            else if (oldShared is JsonArray && addedSettings?["SharedQuickRoutes"] == null && addedProfiles?.Count > 0)
            {
                addedSettings ??= new JsonObject();
                addedSettings["SharedQuickRoutes"] = ProjectProfileRoutes(target);
            }
            Directory.Move(target,currentBackup);
        }
        Directory.Move(old,target);
        var addedFiles=new List<string>();
        try
        {
            if(addedProfiles!=null)
            {
                string path=Path.Combine(target,"profiles.json");var profiles=File.Exists(path)?JsonNode.Parse(File.ReadAllText(path))!.AsArray():new JsonArray();
                foreach(var profile in addedProfiles)if(!profiles.Any(p=>JsonTools.Text(p?["Id"])==JsonTools.Text(profile?["Id"])))profiles.Add(profile?.DeepClone());
                File.WriteAllText(path,profiles.ToJsonString(JsonTools.Options));
            }
            if(addedSettings!=null)
            {
                string path=Path.Combine(target,"settings.json");var settings=File.Exists(path)?JsonNode.Parse(File.ReadAllText(path))!.AsObject():new JsonObject();
                if (legacyProfileRoutes != null) settings["SharedQuickRoutes"] = legacyProfileRoutes;
                foreach(string key in new[]{"Subscriptions","SubscriptionGroups","SharedQuickRoutes","HttpsExcludedDomains","ApprovedImportFiles","ApprovedImportKeys","ZapretApplications"})
                {
                    if(addedSettings[key] is not JsonArray additions)continue;
                    var values=settings[key] as JsonArray??new JsonArray();if(settings[key]==null)settings[key]=values;
                    foreach(var item in additions)
                    {
                        string Identity(JsonNode? n)=>key=="Subscriptions"?JsonTools.Text(n?["Id"]):key=="SharedQuickRoutes"?JsonTools.Text(n?["Kind"])+"|"+JsonTools.Text(n?["Value"]):n?.ToJsonString()??"";
                        var comparison = key == "SharedQuickRoutes" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                        if (!values.Any(n => string.Equals(Identity(n), Identity(item), comparison))) values.Add(item?.DeepClone());
                    }
                }
                File.WriteAllText(path,settings.ToJsonString(JsonTools.Options));
            }
            if(addedResume!=null)
            {
                string path=Path.Combine(target,"settings.json");
                string selected=File.Exists(path)?JsonTools.Text(JsonTools.Object(File.ReadAllText(path))["LastConnectedProfileId"]):"";
                if(selected.Length>0)
                {
                    if(JsonTools.Text(addedResume["ProfileId"])!=selected)addedResume["Draft"]=new JsonObject();
                    addedResume["ProfileId"]=selected;addedResume["SelectedProfileId"]=selected;
                }
                File.WriteAllText(Path.Combine(target,"update-resume.json"),addedResume.ToJsonString(JsonTools.Options));
            }
            if(Directory.Exists(currentBackup))foreach(var path in Directory.EnumerateFiles(currentBackup,"*",SearchOption.AllDirectories))
            {
                string relative=Path.GetRelativePath(currentBackup,path);
                if(relative is "settings.json" or "profiles.json" or "proxy-recovery.json" or "update-resume.json" or "update-resume.json.consumed")continue;
                string destination=Path.Combine(target,relative);if(File.Exists(destination))continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);File.Copy(path,destination);addedFiles.Add(destination);
            }
            foreach(string path in Directory.EnumerateFiles(target,"*.json"))
            {
                var json=JsonNode.Parse(File.ReadAllText(path))!;
                string RewritePath(string text)
                {
                    if(text.StartsWith(old+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return target+text[old.Length..];
                    string installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),LegacyCompatibility.Name);
                    if(text.StartsWith(installed+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Tunnelito")+text[installed.Length..];
                    return text;
                }
                void Rewrite(JsonNode? node)
                {
                    if(node is JsonObject obj)
                    {
                        foreach(string key in obj.Select(x=>x.Key).ToArray())
                            if(obj[key] is JsonValue value&&value.TryGetValue<string>(out var text))
                            {
                                if(key=="Config"&&text.TrimStart().StartsWith('{')){try{var config=JsonNode.Parse(text);Rewrite(config);obj[key]=config!.ToJsonString(JsonTools.Options);}catch(System.Text.Json.JsonException){}}
                                else obj[key]=RewritePath(text);
                            }
                            else Rewrite(obj[key]);
                    }
                    else if(node is JsonArray array)
                    {
                        for(int i=0;i<array.Count;i++)if(array[i] is JsonValue value&&value.TryGetValue<string>(out var text))array[i]=RewritePath(text);else Rewrite(array[i]);
                    }
                }
                Rewrite(json);File.WriteAllText(path+".tmp",json.ToJsonString(JsonTools.Options));File.Move(path+".tmp",path,true);
            }
            File.WriteAllText(Path.Combine(target,"migration-complete.json"),System.Text.Json.JsonSerializer.Serialize(new{Version=2,Backup=backup}));
            return true;
        }
        catch
        {
            foreach(var path in addedFiles)File.Delete(path);
            foreach(var file in Directory.EnumerateFiles(backup))File.Copy(file,Path.Combine(target,Path.GetFileName(file)),true);
            Directory.Move(target,old);if(Directory.Exists(currentBackup))Directory.Move(currentBackup,target);throw;
        }
    }
}
