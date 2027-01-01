using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;
using System.Net.Sockets;
using Status = Tunnelito.MullvadLabSession.Status;

namespace Tunnelito;

internal interface ITunBypassWorker
{
    Task Stop();
}

// Tied to one EngineSession, never to the lifetime of a settings window.
internal sealed class TunBypass
{
    internal sealed record Tunnel(string Alias, int CoreId, long StartedUtc);
    internal sealed record Request(string[] Applications, Tunnel? Owner);
    sealed record Selection(bool Enabled, string[] Paths);

    readonly string path;
    readonly Action<string> log;
    readonly Func<Request, Action<Status>, ITunBypassWorker> start;
    readonly SemaphoreSlim transitions = new(1, 1);
    readonly bool standalone;
    ITunBypassWorker? worker;
    Tunnel? owner;
    bool guard, attached, reconnectForDns;
    long generation;
    string? settingsError;

    internal bool Enabled { get; private set; }
    internal IReadOnlyList<string> Paths { get; private set; } = [];
    internal Status State { get; private set; } = Off();
    internal event Action? Changed;

    internal TunBypass(string path, Action<string> log, bool standalone = false,
        Func<Request, Action<Status>, ITunBypassWorker>? start = null)
    {
        this.path = path;
        this.log = log;
        this.standalone = standalone;
        this.start = start ?? ((request, report) => new MullvadLabSession(request, report));
        try
        {
            if (File.Exists(path))
            {
                var saved = JsonSerializer.Deserialize<Selection>(File.ReadAllText(path));
                if (saved?.Paths == null) throw new InvalidDataException("Список приложений не читается.");
                Paths = Unique(saved.Paths);
                Enabled = saved.Enabled && Paths.Count != 0;
            }
#if TUNNELITO_MULLVAD_LAB
            else if (File.Exists(MullvadRoute.Riot))
            {
                // A suggestion for this lab, never an implicit exception in the main app.
                Paths = [MullvadRoute.Riot];
                Enabled = standalone;
            }
#endif
            if (Enabled) State = Waiting();
        }
        catch (Exception ex)
        {
            settingsError = ex.GetBaseException().Message;
            State = new("error", "Не удалось прочитать список", settingsError);
        }
    }

    static string[] Unique(IEnumerable<string> paths) => paths.Where(s => !string.IsNullOrWhiteSpace(s))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    static Status Off() => new("off", "Обход TUN выключен", "Действуют обычные правила Tunnelito.");
    static Status Waiting() => new("waiting", "Ожидание TUN", "Включи TUN с ядром sing-box. Список применится при подключении.");

    void Report(Status status)
    {
        if (State == status) { Changed?.Invoke(); return; }
        bool newState = State.State != status.State;
        State = status;
        if (newState && status.State is ("active" or "error" or "guard"))
            log(status.Text + (status.State == "error" ? ". " + status.Detail : ""));
        Changed?.Invoke();
    }

    internal Task Save(bool enable, IEnumerable<string> applications)
    {
        var list = Unique(applications);
        return Change(() =>
        {
            bool enabled = enable && list.Length != 0;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(new Selection(enabled, list)));
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            Enabled = enabled;
            Paths = list;
            settingsError = null;
        });
    }

    internal Task StartStandalone()
    {
        if (!standalone) throw new InvalidOperationException("Для обхода нужен TUN текущего подключения.");
        return Change(() => attached = true);
    }

    // Only the transient full tunnel may be extended. Never broaden a profile's explicit routes.
    internal static string PrepareConfig(string config, bool dualStack)
    {
        if (!dualStack) return config;
        var root = JsonTools.Object(config);
        var inputs = (root["inbounds"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(item => JsonTools.Text(item["type"]) == "tun").ToArray();
        if (inputs.Length != 1) return config;
        var tun = inputs[0];
        if (JsonTools.Text(tun["auto_route"]) != "true" || tun["address"] is not JsonArray addresses ||
            tun["route_address"] != null || tun["route_address_set"] != null ||
            addresses.Any(a => IPAddress.TryParse(JsonTools.Text(a).Split('/')[0], out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6))
            return config;

        string id = Guid.NewGuid().ToString("N");
        addresses.Add($"fd{id[..2]}:{id[2..6]}:{id[6..10]}::1/126");
        return root.ToJsonString(JsonTools.Options);
    }

    internal Task Connected(string core, string config, Process process, bool protectedVpn, bool managed = false)
    {
        return Change(() =>
        {
            owner = null;
            attached = false;
            guard = protectedVpn;
            if (core != "sing-box") return;
            var alias = KillSwitch.Tunnel(config);
            if (!alias.StartsWith("Tunnelito-", StringComparison.OrdinalIgnoreCase) || process.HasExited) return;
            owner = new Tunnel(alias, process.Id, process.StartTime.ToUniversalTime().Ticks);
            reconnectForDns = managed && !TunDnsPolicy.Protected(config);
            attached = true;
        });
    }

    internal Task GuardChanged(bool enabled) => Change(() => guard = enabled, () => guard != enabled);

    internal Task Disconnected(int? exitedCore = null) => Change(() =>
    {
        attached = false;
        owner = null;
        guard = false;
    }, () => exitedCore == null || owner?.CoreId == exitedCore);

    // All changes originate on the UI dispatcher. Serialize a stop, a reconnect and
    // an edit even when the previous worker is still releasing its WFP filters.
    async Task Change(Action update, Func<bool>? relevant = null)
    {
        await transitions.WaitAsync();
        try
        {
            if (relevant != null && !relevant()) return;
            update();
            long token = ++generation;
            if (worker != null)
            {
                Report(new("stopping", "Снимаю правила обхода", "Дожидаюсь остановки драйвера."));
                await worker.Stop();
                worker = null;
            }
            if (settingsError != null) { Report(new("error", "Не удалось прочитать список", settingsError)); return; }
            if (!Enabled || Paths.Count == 0) { Report(Off()); return; }
            if (!attached) { Report(Waiting()); return; }
            if (guard)
            {
                Report(new("guard", "Обход приостановлен", "Выход вне VPN заблокирован защитой от обрыва."));
                return;
            }
            if (reconnectForDns)
            {
                Report(new("waiting", "Переподключи TUN", "Список сохранён. При следующем подключении DNS пойдёт через VPN."));
                return;
            }
            Report(new("starting", "Применяю правила", "Проверяю драйвер и подключение."));
            worker = start(new Request(Paths.ToArray(), owner), state =>
            {
                if (token == generation) Report(state);
            });
        }
        catch (Exception ex)
        {
            Report(new("error", "Ошибка обхода TUN", ex.GetBaseException().Message));
        }
        finally { transitions.Release(); }
    }
}
