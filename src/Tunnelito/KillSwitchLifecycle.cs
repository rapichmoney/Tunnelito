namespace Tunnelito;

public static class KillSwitchLifecycle
{
    // Explicit user shutdown is different from an unexpected core failure.
    public static async Task Stop(Func<Task> stop,Action release,Action refreshDns)
    {
        Exception? failure=null;
        try { await stop(); } catch(Exception ex) { failure=ex; }
        try { release(); } catch(Exception ex) { failure=failure==null?ex:new AggregateException(failure,ex); }
        try { refreshDns(); } catch(Exception ex) { failure=failure==null?ex:new AggregateException(failure,ex); }
        if(failure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    // The WFP state and alias are read under the same lock as the replacement.
    // A user release or another interface change invalidates the sampled address.
    public static bool CanRebind(ulong previous, ulong sampled, ulong confirmed, uint activeFilters) =>
        activeFilters != 0 && sampled != 0 && previous != sampled && confirmed == sampled;

    // Only called after validation and pre-arming. Never release protection here:
    // losing both the new connection and the rollback must remain fail-closed.
    public static async Task Replace(Func<Task> stop, Func<Task> start, Func<Task>? restore, Action<string> log)
    {
        try
        {
            await stop();
            await start();
        }
        catch (Exception failure)
        {
            log("Не удалось переключить режим: " + failure.Message);
            try { await stop(); }
            catch (Exception cleanup)
            {
                throw new AggregateException("Не удалось остановить ядра перед восстановлением.", failure, cleanup);
            }
            if (restore != null)
            {
                try { await restore(); }
                catch (Exception rollback)
                {
                    log("Восстановление не удалось: " + rollback.Message);
                    try { await stop(); }
                    catch (Exception cleanup)
                    {
                        throw new AggregateException("Не удалось завершить восстановление.", failure, rollback, cleanup);
                    }
                    throw new AggregateException("Не удалось переключить или восстановить подключение.", failure, rollback);
                }
            }
            throw;
        }
    }
}
