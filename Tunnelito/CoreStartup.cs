using System.Diagnostics;

namespace Tunnelito;
public static class CoreStartup
{
    public static async Task Wait(Process process,Func<bool> ready,TimeSpan timeout,CancellationToken cancellation=default)
    {
        var watch=Stopwatch.StartNew();
        while(true)
        {
            cancellation.ThrowIfCancellationRequested();
            if(process.HasExited)throw new InvalidOperationException($"Ядро завершилось во время запуска: код {process.ExitCode}. Проверь журнал TUN.");
            if(ready())
            {
                await Task.Delay(200,cancellation);
                if(process.HasExited)throw new InvalidOperationException($"Ядро завершилось во время запуска: код {process.ExitCode}. Проверь журнал TUN.");
                if(ready())return;
            }
            if(watch.Elapsed>=timeout)throw new InvalidOperationException("TUN не завершил настройку адреса и маршрута за отведённое время. Новое подключение остановлено.");
            await Task.Delay(100,cancellation);
        }
    }
}
