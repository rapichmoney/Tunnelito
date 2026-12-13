using Tunnelito;

static class KillSwitchStopChecks
{
    public static void Run(Action<bool,string> check)
    {
        var calls=new List<string>();
        KillSwitchLifecycle.Stop(()=>{calls.Add("stop");return Task.CompletedTask;},()=>calls.Add("release"),()=>calls.Add("dns")).GetAwaiter().GetResult();
        check(calls.SequenceEqual(new[]{"stop","release","dns"}),"Explicit shutdown releases protection after stopping and refreshes DNS");
        calls.Clear();var original=new TimeoutException("core exit timeout");Exception? failure=null;
        try{KillSwitchLifecycle.Stop(()=>Task.FromException(original),()=>calls.Add("release"),()=>calls.Add("dns")).GetAwaiter().GetResult();}catch(Exception ex){failure=ex;}
        check(ReferenceEquals(failure,original)&&calls.SequenceEqual(new[]{"release","dns"}),"Core exit timeout cannot skip filter removal or DNS recovery");
        calls.Clear();failure=null;
        try{KillSwitchLifecycle.Stop(()=>Task.FromException(original),()=>throw new IOException("WFP failure"),()=>calls.Add("dns")).GetAwaiter().GetResult();}catch(Exception ex){failure=ex;}
        check(failure is AggregateException aggregate&&aggregate.InnerExceptions.Count==2&&calls.SequenceEqual(new[]{"dns"}),"Cleanup failure preserves both errors and still refreshes DNS");

        Exception? Switch(int stopFailures = 0, bool failNew = false, bool failRestore = false, bool hasPrevious = true)
        {
            calls.Clear();
            Task End()
            {
                calls.Add("stop");
                return stopFailures-- > 0 ? Task.FromException(original) : Task.CompletedTask;
            }
            Task Begin()
            {
                calls.Add("start");
                return failNew ? Task.FromException(original) : Task.CompletedTask;
            }
            Task Restore()
            {
                calls.Add("rollback");
                return failRestore ? Task.FromException(new IOException("old core rejected config")) : Task.CompletedTask;
            }
            try
            {
                KillSwitchLifecycle.Replace(End, Begin, hasPrevious ? Restore : null, _ => { }).GetAwaiter().GetResult();
                return null;
            }
            catch (Exception ex) { return ex; }
        }

        check(Switch() == null && calls.SequenceEqual(["stop", "start"]),
            "Successful switch starts only the candidate");
        check(ReferenceEquals(Switch(stopFailures: 1), original) && calls.SequenceEqual(["stop", "stop", "rollback"]),
            "A stop timeout after pre-arm retries cleanup and restores the previous mode");
        check(Switch(stopFailures: 2) is AggregateException { InnerExceptions.Count: 2 } &&
              calls.SequenceEqual(["stop", "stop"]),
            "An unconfirmed stop does not launch a duplicate core");
        check(ReferenceEquals(Switch(failNew: true), original) && calls.SequenceEqual(["stop", "start", "stop", "rollback"]),
            "Failed candidate restores the old connection and preserves the original error");
        check(Switch(failNew: true, failRestore: true) is AggregateException { InnerExceptions.Count: 2 } &&
              calls.SequenceEqual(["stop", "start", "stop", "rollback", "stop"]),
            "Failed rollback cleans up both attempts and reports both errors");
        check(ReferenceEquals(Switch(failNew: true, hasPrevious: false), original) &&
              calls.SequenceEqual(["stop", "start", "stop"]),
            "An unsuccessful initial connection has no stale rollback target");
        check(KillSwitchLifecycle.CanRebind(11, 12, 12, 2),
            "An active filter pair can follow a recreated TUN");
        check(!KillSwitchLifecycle.CanRebind(11, 12, 12, 0),
            "Emergency release prevents a monitor from re-arming protection");
        check(!KillSwitchLifecycle.CanRebind(11, 12, 13, 2),
            "An adapter replaced during readiness checks is retried on the next tick");
        check(!KillSwitchLifecycle.CanRebind(11, 11, 11, 2) &&
              !KillSwitchLifecycle.CanRebind(11, 0, 0, 2),
            "An unchanged or missing TUN does not replace active filters");
    }
}
