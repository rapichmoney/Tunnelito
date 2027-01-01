using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class Program
{
    internal sealed record Flow(string From, int Source, string To, int Target)
    {
        public Flow Reverse() => new(To, Target, From, Source);
        public override string ToString() => $"{From}:{Source} > {To}:{Target}";
    }

    sealed record Packet(int Component, string Direction, Flow Key, string Flags, string Time);
    sealed record SocketRow(int Pid, int State, Flow Key);
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(byte[]? output, ref int length, bool order, uint family, int tableClass, uint reserved);

    static List<SocketRow> Connections(int pid)
    {
        int length = 0;
        var result = new List<SocketRow>();
        for (int i = 0; i < 5; ++i)
        {
            byte[] bytes = new byte[length + 8192];
            length = bytes.Length;
            uint error = GetExtendedTcpTable(bytes, ref length, false, 2, 5, 0);
            if (error == 122) continue;
            if (error != 0) throw new InvalidOperationException("GetExtendedTcpTable " + error);
            int count = BitConverter.ToInt32(bytes, 0);
            for (int n = 0; n < count; ++n)
            {
                int pos = 4 + 24 * n;
                if (BitConverter.ToInt32(bytes, pos + 20) != pid) continue;
                int state = BitConverter.ToInt32(bytes, pos);
                var from = new IPAddress(bytes.AsSpan(pos+4, 4));
                var to = new IPAddress(bytes.AsSpan(pos+12, 4));
                if (IPAddress.IsLoopback(to) || to.Equals(IPAddress.Any)) continue;
                int Port(int b) => bytes[pos+b] * 256 + bytes[pos+b+1];
                result.Add(new(pid, state, new(from.ToString(), Port(8), to.ToString(), Port(16))));
            }
            return result;
        }
        throw new IOException("Изменился размер таблицы сокетов.");
    }

    sealed class Capture : IDisposable
    {
        readonly string dir;
        bool active;
        internal Capture(string name, params int[] components)
        {
            dir = Path.Combine(folder, name);
            Directory.CreateDirectory(dir);
            var ids = components.Distinct().Select(i => i.ToString()).ToArray();
            var start = PktMon(["start", "--capture", "--comp", ..ids, "--pkt-size", "74",
                "--file-name", Path.Combine(dir, "trace.etl"), "--file-size", "512"]);
            active = true;
            try
            {
                File.WriteAllText(Path.Combine(dir, "start.txt"), start);
                Log("PktMon " + name + " · ID " + string.Join(", ", ids));
            }
            catch { Dispose(); throw; }
        }

        static string PktMon(params string[] args)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pktmon.exe")) {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000)) throw new TimeoutException("PktMon " + args[0]);
            string answer = stdout.Result + stderr.Result;
            if (process.ExitCode != 0) throw new IOException("PktMon " + args[0] + " " + process.ExitCode + ": " + answer);
            return answer;
        }

        internal static int Component(int index)
        {
            var adapter = NetworkInterface.GetAllNetworkInterfaces().Single(n => n.OperationalStatus == OperationalStatus.Up &&
                n.Supports(NetworkInterfaceComponent.IPv4) && n.GetIPProperties().GetIPv4Properties().Index == index);
            string json = PktMon("list", "--json");
            using var doc = JsonDocument.Parse(json);
            var choices = doc.RootElement.EnumerateArray().SelectMany(g => g.GetProperty("Components").EnumerateArray())
                .Where(c => c.GetProperty("Name").GetString() == Regex.Replace(adapter.Description, @" #\d+$", "") &&
                    c.TryGetProperty("Properties", out var props) && props.EnumerateArray().Any(p =>
                        p.GetProperty("Name").GetString() == "ifIndex" && p.GetProperty("Value").ToString() == index.ToString()) &&
                    c.GetProperty("DriverName").GetString() != "netadaptercx.sys").ToArray();
            Require(choices.Length == 1, "Неоднозначный компонент PktMon " + adapter.Name);
            int id = choices[0].GetProperty("Id").GetInt32();
            Log($"{adapter.Name} · ifIndex {index} · {adapter.Description} · PktMon {id}");
            return id;
        }

        public void Dispose()
        {
            if (!active) return;
            var output = PktMon("stop");
            active = false;
            File.WriteAllText(Path.Combine(dir, "stop.txt"), output);
        }

        internal List<Packet> Finish()
        {
            Dispose();
            var text = Path.Combine(dir, "packets.txt");
            PktMon("etl2txt", Path.Combine(dir, "trace.etl"), "--out", text);
            var packets = new List<Packet>();
            bool lossless = false;
            int id = 0;
            string direction = "", time = "";
            var component = new Regex(@"::\d{4}-\d\d-\d\d (?<time>[\d:.]+) .*?\b(?<dir>Tx|Rx)\s*,.*?(?:компонент|component)\s+(?<id>\d+),", RegexOptions.IgnoreCase);
            var endpoint = new Regex(@"(?<src>(?:\d{1,3}\.){3}\d{1,3})\.(?<sport>\d+) > (?<dst>(?:\d{1,3}\.){3}\d{1,3})\.(?<dport>\d+): (?:Flags \[(?<flags>[^]]*)\]|(?<flags>UDP),)");
            foreach (var line in File.ReadLines(text))
            {
                if (line.Contains("EventsLost: 0,") && line.Contains("BuffersLost: 0,")) lossless = true;
                if (line.StartsWith('['))
                {
                    Match header = component.Match(line);
                    id = header.Success ? int.Parse(header.Groups["id"].Value) : 0;
                    direction = header.Groups["dir"].Value;
                    time = header.Groups["time"].Value;
                    continue;
                }
                if (id == 0) continue;
                var m = endpoint.Match(line);
                if (!m.Success) continue;
                string G(string key) => m.Groups[key].Value;
                packets.Add(new(id, direction, new(G("src"), int.Parse(G("sport")), G("dst"), int.Parse(G("dport"))), G("flags"), time));
                id = 0;
            }
            Require(lossless && packets.Any(p => p.Flags != "UDP"), "Нет подтверждения записи TCP без потерь.");
            return packets;
        }
    }
}
