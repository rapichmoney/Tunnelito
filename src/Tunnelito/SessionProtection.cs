namespace Tunnelito;

public sealed partial class EngineSession
{
    readonly object protectionGate = new();
    System.Threading.Timer? protectionMonitor;
    int protectionRevision;

    void StopProtectionMonitor()
    {
        lock (protectionGate)
        {
            protectionRevision++;
            protectionMonitor?.Dispose();
            protectionMonitor = null;
        }
    }

    void StartProtectionMonitor()
    {
        StopProtectionMonitor();
        if (!store.Settings.KillSwitchEnabled || !ProxyRunning || ActiveProfile == null ||
            Environment.GetEnvironmentVariable("TUNNELITO_DATA_DIR") != null) return;

        var process = Proxy;
        string core = Executable(ActiveProfile, activeSettings ?? store.Settings);
        string config = ActiveRuntimeConfig, tunnel = KillSwitch.Tunnel(config), lastError = "";
        var interval = TimeSpan.FromSeconds(2);
        lock (protectionGate)
        {
            int revision = protectionRevision;
            protectionMonitor = new System.Threading.Timer(_ =>
            {
                lock (protectionGate)
                {
                    if (revision != protectionRevision || !store.Settings.KillSwitchEnabled ||
                        !ReferenceEquals(Proxy, process) || !Alive(process)) return;
                    try
                    {
                        if (busy) return;
                        if (KillSwitch.RefreshBinding(core, tunnel, () => TunRuntime.Ready(config)))
                            log("Kill switch: привязка обновлена после пересоздания интерфейса TUN.");
                        lastError = "";
                    }
                    catch (Exception ex)
                    {
                        if (ex.Message != lastError)
                        {
                            lastError = ex.Message;
                            log("Kill switch: не удалось проверить привязку TUN: " + ex.Message);
                        }
                    }
                    finally
                    {
                        // One-shot scheduling prevents overlapping callbacks on slow WFP calls.
                        if (revision == protectionRevision)
                            protectionMonitor?.Change(interval, Timeout.InfiniteTimeSpan);
                    }
                }
            }, null, interval, Timeout.InfiniteTimeSpan);
        }
    }
}
