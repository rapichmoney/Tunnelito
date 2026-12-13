using System.Text.Json;
using Tunnelito;

static class JournalRotationChecks
{
    public static void Run(Action<bool,string> check)
    {
        string? previous=Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR");
        string folder=Path.Combine(Path.GetTempPath(),"Tunnelito-journal-rotation-"+Guid.NewGuid().ToString("N"));
        try
        {
            Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR",folder);Directory.CreateDirectory(ProgramJournal.Folder);
            string day=DateTime.UtcNow.ToString("yyyy-MM-dd"),original=Path.Combine(ProgramJournal.Folder,day+".ndjson");
            string row=JsonSerializer.Serialize(new{time=DateTimeOffset.UtcNow,message=new string('x',1000)})+"\n";
            File.WriteAllText(original,string.Concat(Enumerable.Repeat(row,4200)));long size=new FileInfo(original).Length;
            ProgramJournal.Write("rotation-first");
            string first=Path.Combine(ProgramJournal.Folder,day+"-0001.ndjson");
            check(File.Exists(first)&&new FileInfo(original).Length==size,"Full daily journal rotates without discarding history or new events");
            check(ProgramJournal.Snapshot().Any(x=>x.Contains("rotation-first")),"Snapshot includes newest rotated record even if legacy filename sorts after segments");
            File.WriteAllText(first,string.Concat(Enumerable.Repeat(row,4200)));
            ProgramJournal.Write("rotation-second password=rotation-secret");
            string second=Path.Combine(ProgramJournal.Folder,day+"-0002.ndjson");
            check(File.Exists(second)&&!File.ReadAllText(second).Contains("rotation-secret"),"Further segments keep writing with credential redaction");
            var positions=new Dictionary<string,int>{{Path.GetFileName(original),4200},{Path.GetFileName(first),4200}};
            File.WriteAllText(Path.Combine(folder,"support-cursor.json"),JsonSerializer.Serialize(positions));
            var pending=ProgramJournal.Pending();
            check(pending.Logs.Length==1&&pending.Logs[0].Contains("rotation-second"),"Upload cursor continues across rotated files without replaying older segments");
            ProgramJournal.Acknowledge(pending);check(ProgramJournal.Pending().Logs.Length==0,"Acknowledged rotated records leave the upload queue");
        }
        finally{Environment.SetEnvironmentVariable("TUNNELITO_DATA_DIR",previous);}
    }
}
