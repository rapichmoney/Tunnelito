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
    public static string CertificateFolder=>Directory.Exists(DefaultFolder)?DefaultFolder:Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),LegacyCompatibility.Name))?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),LegacyCompatibility.Name):DefaultFolder;
    public static void EnsureMigrated()
    {
        using var mutex=new Mutex(false,@"Local\Tunnelito.Migration."+System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);
        try{try{mutex.WaitOne();}catch(AbandonedMutexException){}Migrate(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));}finally{mutex.ReleaseMutex();}
    }
    public static bool Migrate(string localRoot)
    {
        string old=Path.Combine(localRoot,LegacyCompatibility.Name),target=Path.Combine(localRoot,"Tunnelito");
        if(!Directory.Exists(old)||Directory.Exists(target))return false;
        if((File.GetAttributes(old)&FileAttributes.ReparsePoint)!=0)throw new IOException("Каталог прежних данных является ссылкой. Автоматический перенос остановлен.");
        string backup=Path.Combine(localRoot,"Tunnelito-migration-backups",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(backup);
        foreach(string name in new[]{"settings.json","profiles.json","proxy-recovery.json","update-resume.json"})
            if(File.Exists(Path.Combine(old,name))){var text=File.ReadAllText(Path.Combine(old,name));_ = JsonNode.Parse(text);File.Copy(Path.Combine(old,name),Path.Combine(backup,name));}
        Directory.Move(old,target);
        try
        {
            foreach(string name in new[]{"settings.json","profiles.json"})
            {
                string path=Path.Combine(target,name);if(!File.Exists(path))continue;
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
            File.WriteAllText(Path.Combine(target,"migration-complete.json"),System.Text.Json.JsonSerializer.Serialize(new{Version=1,Backup=backup}));
            return true;
        }
        catch
        {
            foreach(var file in Directory.EnumerateFiles(backup))File.Copy(file,Path.Combine(target,Path.GetFileName(file)),true);
            Directory.Move(target,old);throw;
        }
    }
}
