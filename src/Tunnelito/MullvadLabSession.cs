using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;

namespace Tunnelito;

// The child resets its driver on EOF, including when the parent process dies.
internal sealed class MullvadLabSession : ITunBypassWorker
{
    internal sealed record Status(string State, string Text, string Detail, Dictionary<string, int>? Processes = null);
    readonly Process worker;
    readonly Task pump;
    readonly Action<Status> report;
    readonly Task<string> errors;
    bool stopping;

    internal MullvadLabSession(TunBypass.Request request, Action<Status> report)
    {
        this.report = report;
        var start = new ProcessStartInfo(Environment.ProcessPath!, "--mullvad-worker")
        {
            WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        worker = Process.Start(start) ?? throw new InvalidOperationException("Не запустился модуль обхода TUN.");
        errors = worker.StandardError.ReadToEndAsync();
        try { worker.StandardInput.WriteLine(JsonSerializer.Serialize(request)); }
        catch { worker.StandardInput.Close(); worker.Dispose(); throw; }
        pump = Pump();
    }

    async Task Pump()
    {
        string? failure = null;
        try
        {
            while (await worker.StandardOutput.ReadLineAsync() is { } line)
            {
                var status = JsonSerializer.Deserialize<Status>(line);
                if (status == null) continue;
                if (status.State == "error") failure = status.Detail;
                if (!stopping) report(status);
            }
            await worker.WaitForExitAsync();
            var stderr = await errors;
            if (worker.ExitCode != 0 || !stopping) failure ??= stderr.Length is > 0 and < 320
                ? stderr : $"Модуль обхода завершился с кодом {worker.ExitCode}.";
        }
        catch (Exception ex) { failure = ex.Message; }
        finally
        {
            worker.StandardInput.Close();
            worker.Dispose();
        }
        if (failure != null)
        {
            if (stopping) throw new InvalidOperationException(failure);
            report(new("error", "Обход TUN остановлен", failure));
        }
    }

    public async Task Stop()
    {
        if (!stopping && !pump.IsCompleted)
        {
            stopping = true;
            worker.StandardInput.Close();
        }
        await pump.WaitAsync(TimeSpan.FromSeconds(12));
    }

    internal static async Task<int> Worker()
    {
        if (!EngineSession.IsAdmin() || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        string? last = null;
        void Report(Status status)
        {
            var json = JsonSerializer.Serialize(status);
            if (json == last) return;
            output.WriteLine(json);
            last = json;
        }
        try
        {
            var request = JsonSerializer.Deserialize<TunBypass.Request>(input.ReadLine() ?? "null");
            if (request?.Applications is not { Length: > 0 } applications) return 2;
            var expected = request.Owner;
#if !TUNNELITO_MULLVAD_LAB
            if (expected == null || !expected.Alias.StartsWith("Tunnelito-", StringComparison.OrdinalIgnoreCase)) return 2;
#endif
            using var core = expected == null ? null : Process.GetProcessById(expected.CoreId);
            if (core != null && (core.HasExited || core.StartTime.ToUniversalTime().Ticks != expected!.StartedUtc))
                throw new InvalidOperationException("Сменился процесс VPN. Обход не включён.");
            foreach (var path in applications) _ = MullvadProcessTable.Image(path);
            int changed = 1;
            void Invalidate(object? sender, EventArgs e) => Interlocked.Exchange(ref changed, 1);
            NetworkChange.NetworkAddressChanged += Invalidate;
            MullvadRoute? route = null;
            void Detach()
            {
                var old = route;
                route = null;
                old?.Dispose();
            }
            try
            {
                var shutdown = Task.Run(() => input.ReadLine());
                long nextRefresh = 0;
                long nextProcessCheck = 0;
                while (!shutdown.IsCompleted && core?.HasExited != true)
                {
                    if (KillSwitch.Armed)
                    {
                        Detach();
                        Report(new("guard", "Действует защита от обрыва", "Обход приостановлен. Системный kill switch запрещает выход через Ethernet."));
                        nextRefresh = 0;
                    }
                    else
                    {
                        long now = Environment.TickCount64;
                        if (Interlocked.Exchange(ref changed, 0) != 0 || now >= nextRefresh || route != null && now >= nextProcessCheck)
                        {
                            MullvadInterfaces? network = null;
                            try
                            {
                                network = MullvadInterfaces.Detect(expected?.Alias);
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or NetworkInformationException)
                            {
                                Detach();
                                Report(new("waiting", "Ожидание подключения", ex.Message));
                            }
                            if (network != null && route?.Network != network)
                            {
                                Detach();
                                if (shutdown.IsCompleted || core?.HasExited == true) break;
                                if (KillSwitch.Armed) continue;
                                route = MullvadRoute.Open(network, applications, _ => { });
                                nextProcessCheck = 0;
                            }
                            nextRefresh = now + (route == null ? 2500 : 15000);
                        }
                        if (route != null && now >= nextProcessCheck)
                        {
                            // Network changes were resolved just above. A second adapter lookup
                            // here can race with a TUN reconnect and terminate the worker.
                            route.CheckDevice();
                            var confirmed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                            foreach (string file in applications)
                            {
                                foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file)))
                                {
                                    using (process)
                                    {
                                        try
                                        {
                                            if (!file.Equals(process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                                            route.VerifyImage(process.Id, file, true);
                                            confirmed[file] = process.Id;
                                        }
                                        catch (Exception) when (process.HasExited) { }
                                    }
                                }
                            }
                            Report(new("active", "Обход TUN включён", route.Network.Tunnel + " → " + route.Network.PhysicalName +
                                (route.Network.PhysicalV6 == null ? " · IPv4" : " · IPv4 и IPv6"), confirmed));
                            nextProcessCheck = now + 3000;
                        }
                    }
                    await Task.WhenAny(shutdown, Task.Delay(750));
                }
            }
            finally
            {
                NetworkChange.NetworkAddressChanged -= Invalidate;
                Detach();
            }
            return 0;
        }
        catch (Exception ex)
        {
            try { Report(new("error", "Не удалось применить правило", ex.GetBaseException().Message)); } catch (IOException) { }
            return 1;
        }
    }
}
