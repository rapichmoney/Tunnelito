namespace Tunnelito;

public enum HealthChange { None, Lost, Restored }

public sealed class ServerHealth
{
    int failures;
    public bool WaitingForNetwork { get; private set; }
    public bool Unavailable => WaitingForNetwork || failures == 3;
    public bool SuspendForNetwork()
    {
        if (WaitingForNetwork) return false;
        WaitingForNetwork = true;
        failures = 0;
        return true;
    }
    public void MarkUnavailable() { WaitingForNetwork = false; failures = 3; }
    public int DelaySeconds => failures is 1 or 2 ? 15 : 60;
    public void Reset() { failures = 0; WaitingForNetwork = false; }
    public HealthChange Record(bool success)
    {
        if (success)
        {
            bool restored = Unavailable;
            Reset();
            return restored ? HealthChange.Restored : HealthChange.None;
        }
        if (failures == 3) return HealthChange.None;
        if (++failures < 3) return HealthChange.None;
        WaitingForNetwork = false;
        return HealthChange.Lost;
    }
}
