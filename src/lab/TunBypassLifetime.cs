namespace Tunnelito;

// Coordinates an already prepared driver with a single TUN process.
// The caller owns driver initialization, WFP registration and the EXE list.
internal sealed class TunBypassLifetime(Func<Task> activate, Func<Task> reset)
{
    readonly SemaphoreSlim gate = new(1, 1);
    bool resetRequired;

    internal async Task Run(Task tunExited, CancellationToken stopping)
    {
        await gate.WaitAsync(stopping);
        try
        {
            if (resetRequired)
                throw new InvalidOperationException("The previous split tunnel configuration has not been reset.");
            stopping.ThrowIfCancellationRequested();
            if (tunExited.IsCompleted) return;

            // Even a failed activation can leave part of the driver state configured.
            resetRequired = true;
            try
            {
                await activate();
                await tunExited.WaitAsync(stopping);
            }
            finally
            {
                // Cleanup must run after cancellation and after unexpected core exit.
                await reset();
                resetRequired = false;
            }
        }
        finally { gate.Release(); }
    }

    internal async Task RetryReset()
    {
        await gate.WaitAsync();
        try
        {
            if (!resetRequired) return;
            await reset();
            resetRequired = false;
        }
        finally { gate.Release(); }
    }
}
