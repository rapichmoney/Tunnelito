using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Tunnelito;

internal static partial class Program
{
    static string folder = "";
    static void Log(string text)
    {
        string line = $"{DateTimeOffset.Now:O} {text}";
        Console.WriteLine(line);
        if (folder != "") File.AppendAllText(Path.Combine(folder, "run.log"), line + Environment.NewLine);
    }

    static void Require(bool ok, string assertion)
    {
        if (!ok) throw new InvalidOperationException(assertion);
    }

    static int RiotPid()
    {
        var ids = new List<int>();
        foreach (var p in Process.GetProcessesByName("RiotClientServices"))
        {
            using (p)
            {
                if (string.Equals(p.MainModule?.FileName, MullvadRoute.Riot, StringComparison.OrdinalIgnoreCase)) ids.Add(p.Id);
            }
        }
        Require(ids.Count == 1, $"Ожидается один RiotClientServices.exe по заданному пути. Найдено {ids.Count}.");
        return ids[0];
    }

    static void CheckTables()
    {
        using var driver = MullvadDriverLease.OpenVerifiedImage();
        string nt = MullvadProcessTable.Image(MullvadRoute.Riot);
        var config = MullvadSplitConfiguration.Encode([nt, nt.ToUpperInvariant()]);
        Require(BitConverter.ToUInt64(config) == 1 && BitConverter.ToUInt64(config, 8) == (ulong)config.Length &&
            BitConverter.ToUInt64(config, 16) == 0 && BitConverter.ToUInt16(config, 24) == nt.Length * 2 &&
            Encoding.Unicode.GetString(config.AsSpan(32)) == nt, "EXE format check");
        try { MullvadSplitConfiguration.Encode([MullvadRoute.Riot]); throw new Exception("DOS paths must be rejected"); }
        catch (ArgumentException) { }
        var rows = MullvadProcessTable.Encode([new(21, 22, 100, nt), new(22, 21, 102, ""), new(23, 21, 103, nt)]);
        Require(BitConverter.ToUInt64(rows, 24) == 0 && BitConverter.ToUInt64(rows, 56) == 21 &&
            BitConverter.ToUInt64(rows, 96) == (ulong)nt.Length*2, "Process table layout or PID reuse");
        Require(Encoding.Unicode.GetString(MullvadProcessTable.Snapshot()).Contains(nt, StringComparison.OrdinalIgnoreCase),
            "Нет пути Riot в таблице процессов Windows");
        Log($"Драйвер SHA-256 и форматы x64 проверены. Riot PID {RiotPid()}, NT-путь {nt}.");
    }

    static bool integrated;

    static async Task<int> Main(string[] args)
    {
        if (args.Length != 1 || args[0] is not ("preflight" or "device" or "routes" or "failure" or "observe" or "observe-failure" or "attached-failure" or "integrated" or "integrated-failure")) return 2;
        integrated = args[0] is "integrated" or "integrated-failure";
        try
        {
            folder = Path.Combine(AppContext.BaseDirectory, "evidence", $"{DateTime.Now:yyyyMMdd-HHmmss}-{args[0]}-{Environment.ProcessId}");
            Directory.CreateDirectory(folder);
            Log("Начало " + args[0]);
            CheckTables();
            var network = MullvadInterfaces.Detect();
            Log(JsonSerializer.Serialize(new { network.Tunnel, network.TunnelIndex, network.EthernetIndex }));
            if (args[0] == "preflight") return 0;
            using var identity = WindowsIdentity.GetCurrent();
            Require(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator), "Нужны права администратора.");
            if (args[0] == "attached-failure")
            {
                await Failure(network, attachToTestAdapter: true);
                Log("DONE attached-failure");
                return 0;
            }
            if (args[0] is "observe-failure" or "integrated-failure")
            {
                CheckOwner();
                await Failure(network);
                CheckOwner();
                Log("DONE " + args[0]);
                return 0;
            }
            if (args[0] is "observe" or "integrated")
            {
                await Routes(network, RiotPid());
                Log("DONE " + args[0]);
                return 0;
            }
            using (var route = MullvadRoute.Open(network, [MullvadRoute.Riot], Log))
            {
                int pid = RiotPid();
                route.VerifyImage(pid, MullvadRoute.Riot, true);
                if (args[0] == "routes") await Routes(network, pid, route);
                if (args[0] == "failure") await Failure(network, route);
                route.Check();
            }
            Log("DONE " + args[0]);
            return 0;
        }
        catch (Exception ex) { Log("FAIL " + ex); return 1; }
    }



}
