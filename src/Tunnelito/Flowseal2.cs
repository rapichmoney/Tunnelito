using System.IO;
using System.Text.RegularExpressions;

namespace Tunnelito;

public static class Flowseal2
{
    // Opaque strategy reference consumed after Tunnelito has applied all route filters.
    const string Prefix = "--dpi-desync-flowseal2=";
    public static bool IsV2(string? exe) => string.Equals(Path.GetFileName(exe),"winws2.exe",StringComparison.OrdinalIgnoreCase);
    static string[] Init(string bin)
    {
        var lua = Path.Join(Directory.GetParent(bin)!.FullName,"lua");
        return new[]{"blobs.lua","zapret-lib.lua","zapret-antidpi.lua"}.Select(name =>
        {
            var path = Path.Join(lua,name);
            if (!File.Exists(path)) throw new InvalidDataException("В пакете zapret2 отсутствует " + name);
            return "--lua-init=@" + path;
        }).ToArray();
    }
    static string[] Tcp(string file)
    {
        var text = Regex.Replace(File.ReadAllText(file),@"\^\r?\n"," ");
        var block = Regex.Split(text,@"\s--new\b").FirstOrDefault(b =>
            Regex.IsMatch(b,@"--filter-tcp=(80,)?443\s") && b.Contains("%LISTS%list-general.txt",StringComparison.OrdinalIgnoreCase));
        if (block == null) return [];
        var args = Regex.Matches(block,@"--(?:payload|lua-desync)=\S+").Select(m=>m.Value).ToArray();
        if (!args.Any(a=>a.StartsWith("--lua-desync=")) || args.Any(a=>!Regex.IsMatch(a,
            @"^--(?:payload=(?:tls_client_hello|http_req)(?:,http_req)?|lua-desync=(?:fake|fakedsplit|multisplit|hostfakesplit|multidisorder)(?::[a-zA-Z0-9_.,=:+-]+)?)$"))) return [];
        return args;
    }
    public static string StrategyKey(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        if (!Regex.IsMatch(name,@"^general( \([A-Z0-9 ]+\))?$") || Tcp(file).Length == 0) return "";
        return Prefix + name;
    }
    public static void Bind(Preferences p,string exe)
    {
        if (IsV2(exe) || IsV2(p.ZapretExe))
        {
            var choices = FlowsealStrategies.Load(exe);
            string? name = null;
            if (!string.IsNullOrWhiteSpace(p.StrategyList))
                name = ZapretAudit.Parse(p.StrategyList).FirstOrDefault(s=>s.Arguments.Trim()==p.ZapretArgs.Trim())?.Name;
            var selected = choices.FirstOrDefault(s=>s.Name==name || s.Arguments==p.ZapretArgs)
                ?? choices.FirstOrDefault(s=>s.Name=="Flowseal / general") ?? choices[0];
            p.ZapretArgs = selected.Arguments;
            p.StrategyList = FlowsealStrategies.Format(choices);
        }
        else
        {
            p.ZapretArgs=CoreRepair.RebindZapret(p.ZapretArgs,p.ZapretExe,exe);
            p.StrategyList=CoreRepair.RebindZapret(p.StrategyList,p.ZapretExe,exe);
            if (string.IsNullOrWhiteSpace(p.ZapretArgs))
            {
                var choices=FlowsealStrategies.Load(exe);
                p.ZapretArgs=choices[0].Arguments;
                if(string.IsNullOrWhiteSpace(p.StrategyList))p.StrategyList=FlowsealStrategies.Format(choices);
            }
        }
        p.ZapretExe=exe;
    }
    public static string[] Compile(string exe,string[] original)
    {
        if (!IsV2(exe)) return original;
        var bin=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        var result=new List<string>(Init(bin));
        bool udp=false, quic=false, emitted=false;
        foreach (var arg in original)
        {
            if (arg=="--new") { udp=false; quic=false; emitted=false; }
            if (arg.StartsWith("--filter-udp=")) udp=true;
            if (arg.StartsWith("--filter-l7=quic")) quic=true;
            if (arg.StartsWith(Prefix,StringComparison.Ordinal))
            {
                var name=arg[Prefix.Length..];
                if (!Regex.IsMatch(name,@"^general( \([A-Z0-9 ]+\))?$")) throw new InvalidDataException("Некорректное имя стратегии zapret2.");
                var args=Tcp(Path.Join(Directory.GetParent(bin)!.FullName,name+".bat"));
                if (args.Length==0) throw new InvalidDataException("В стратегии нет параметров TCP для zapret2.");
                result.AddRange(args);
            }
            else if (arg.StartsWith("--dpi-desync"))
            {
                if (!udp) throw new InvalidDataException("Выбери стратегию Flowseal 2.x для zapret2.");
                if (!emitted)
                {
                    result.Add(quic ? "--out-range=-n3" : "--out-range=-n12");
                    result.Add(quic ? "--payload=quic_initial" : "--payload=all");
                    result.Add(quic ? "--lua-desync=fake:blob=quic_google:repeats=6" : "--lua-desync=fake:blob=stun:repeats=6:payload=all");
                    emitted=true;
                }
            }
            else if(arg.StartsWith("--wf-tcp=") || arg.StartsWith("--wf-udp=")) result.Add(arg.Insert(8,"-out"));
            else if(arg=="--new" || arg.StartsWith("--filter-") || arg.StartsWith("--hostlist-domains=") || arg.StartsWith("--ipset-ip=")) result.Add(arg);
            else throw new InvalidDataException("Параметр не поддерживается в zapret2.");
        }
        return result.ToArray();
    }
}
