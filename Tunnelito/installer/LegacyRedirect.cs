using System;
using System.Diagnostics;
using System.IO;
class LegacyRedirect
{
    [STAThread]static void Main(string[] args)
    {
        string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Tunnelito","Tunnelito.exe");
        if(!File.Exists(file))return;
        string arguments="";Guid token;
        if(args.Length==2&&args[0]=="--resume-update"&&Guid.TryParseExact(args[1],"N",out token))arguments="--resume-update "+token.ToString("N");
        if(args.Length==1&&args[0]=="--windows-startup")arguments=args[0];
        Process.Start(new ProcessStartInfo(file,arguments){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(file)});
    }
}
