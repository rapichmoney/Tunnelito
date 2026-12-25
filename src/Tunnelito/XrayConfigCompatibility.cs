using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tunnelito;

public static class XrayConfigCompatibility
{
    static readonly Version FlatVlessMinimum = new(26, 12, 22);
    static readonly object CacheLock = new();
    static readonly Dictionary<string, (DateTime LastWriteUtc, Version? Version)> VersionCache = new(StringComparer.OrdinalIgnoreCase);

    public static string ForExecutable(string json, string executable)
    {
        if (!SupportsFlatVless(executable)) return json;
        return ToFlatVless(json);
    }

    static bool SupportsFlatVless(string executable)
    {
        var path = Path.GetFullPath(executable);
        if (!File.Exists(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        var stamp = File.GetLastWriteTimeUtc(path);
        lock (CacheLock)
            if (VersionCache.TryGetValue(path, out var cached) && cached.LastWriteUtc == stamp)
                return cached.Version is not null && cached.Version >= FlatVlessMinimum;

        Version? version = null;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path, "version")
            {
                WorkingDirectory = Path.GetDirectoryName(path)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process is not null)
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (process.WaitForExit(3000))
                {
                    var output = stdout.GetAwaiter().GetResult() + "\n" + stderr.GetAwaiter().GetResult();
                    var match = Regex.Match(output, @"(?<!\d)v?(\d+)\.(\d+)\.(\d+)(?!\d)");
                    if (match.Success && System.Version.TryParse($"{match.Groups[1]}.{match.Groups[2]}.{match.Groups[3]}", out var parsed)) version = parsed;
                }
                else process.Kill(true);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }

        lock (CacheLock) VersionCache[path] = (stamp, version);
        return version is not null && version >= FlatVlessMinimum;
    }

    public static string ToFlatVless(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("Конфигурация Xray должна быть JSON-объектом.");
        if (root["outbounds"] is not JsonArray outbounds) return json;
        foreach (var outbound in outbounds.OfType<JsonObject>().Where(o => string.Equals((string?)o["protocol"], "vless", StringComparison.OrdinalIgnoreCase)))
        {
            if (outbound["settings"] is not JsonObject settings || settings["vnext"] is not JsonArray vnext) continue;
            if (vnext.Count != 1 || vnext[0] is not JsonObject endpoint || endpoint["users"] is not JsonArray users || users.Count != 1 || users[0] is not JsonObject user)
                throw new FormatException("Обновлённый Xray требует одного сервера и одного пользователя в каждом VLESS-подключении. Этот профиль использует несколько записей. Выбери прежнее ядро Xray или создай профиль на один сервер.");

            var flat = new JsonObject();
            foreach (var item in endpoint)
                if (item.Key != "users") flat.Add(item.Key, item.Value?.DeepClone());
            foreach (var item in user)
            {
                if (flat.ContainsKey(item.Key)) throw new FormatException("Конфигурация Xray содержит совпадающие поля сервера и пользователя VLESS.");
                flat.Add(item.Key, item.Value?.DeepClone());
            }
            foreach (var item in settings)
            {
                if (item.Key == "vnext") continue;
                if (flat.ContainsKey(item.Key)) throw new FormatException("Конфигурация Xray содержит поле, которое нельзя перенести в обновлённый формат VLESS.");
                flat.Add(item.Key, item.Value?.DeepClone());
            }
            outbound["settings"] = flat;
        }
        return root.ToJsonString();
    }
}
