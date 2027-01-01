using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Tunnelito;

// Never open, stop or replace a service created by the user's Mullvad client.
// Keep the exact, signed image locked against writes/deletion while it is in use.
internal sealed class MullvadDriverLease : IDisposable
{
    internal const string Name = "mullvad-split-tunnel";
    internal const string Hash = "B5C6D9A1C5B467DD82CB4FDB78AAA5314CB8DF945088B4457D95D14C03061654";
    IntPtr service;
    FileStream? image;
    bool started;

    internal static FileStream OpenVerifiedImage()
    {
        if (!Environment.Is64BitProcess || RuntimeInformation.OSArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("Для этого драйвера нужна Windows x64.");
        var file = File.Open(Path.Combine(AppContext.BaseDirectory, "mullvad", Name + ".sys"),
            FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (Convert.ToHexString(SHA256.HashData(file)) != Hash)
                throw new InvalidDataException("Содержимое драйвера Mullvad изменилось. Запуск отменён.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    internal void Start()
    {
        image = OpenVerifiedImage();
        var manager = OpenSCManagerW(null, null, 3 /* CONNECT | CREATE_SERVICE */);
        if (manager == IntPtr.Zero) throw Error("Нет доступа к диспетчеру служб Windows");
        try
        {
            service = CreateServiceW(manager, Name, "Tunnelito · Mullvad Split Tunnel",
                0x10034 /* DELETE, START, STOP, QUERY_STATUS */, 1, 3, 1, image.Name,
                null, IntPtr.Zero, null, null, null);
            if (service == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                if (error is 1072 or 1073) throw new InvalidOperationException("Служба Mullvad уже существует. Tunnelito оставил её без изменений.");
                throw Error("Windows не создала службу драйвера Mullvad", error);
            }
        }
        finally { CloseServiceHandle(manager); }
        if (!StartServiceW(service, 0, IntPtr.Zero)) throw Error("Windows не загрузила драйвер Mullvad");
        started = true;
        WaitFor(4);
    }

    void WaitFor(uint state)
    {
        for (int i = 0; i < 100; ++i)
        {
            if (!QueryServiceStatus(service, out var s)) throw Error("Не удалось проверить состояние драйвера");
            if (s.State == state) return;
            if (s.State == 1) throw Error("Драйвер не запустился", (int)s.ExitCode);
            Thread.Sleep(50);
        }
        throw new TimeoutException("Windows не завершила смену состояния драйвера Mullvad.");
    }

    public void Dispose()
    {
        var handle = service;
        try
        {
            if (handle == IntPtr.Zero) return;
            try
            {
                if (started)
                {
                    if (!ControlService(handle, 1, out _) && Marshal.GetLastWin32Error() != 1062)
                        throw Error("Не удалось остановить драйвер Mullvad");
                    WaitFor(1);
                }
            }
            finally
            {
                if (!DeleteService(handle)) throw Error("Не удалось удалить службу драйвера Mullvad");
            }
        }
        finally
        {
            service = IntPtr.Zero;
            if (handle != IntPtr.Zero) CloseServiceHandle(handle);
            image?.Dispose();
        }
    }

    static Exception Error(string text, int? code = null)
    {
        var n = code ?? Marshal.GetLastWin32Error();
        return new Win32Exception(n, $"{text}. Код Windows {n}.");
    }

    [StructLayout(LayoutKind.Sequential)] struct ServiceStatus
    {
        public uint Type, State, Accepted, ExitCode, SpecificError, Checkpoint, WaitHint;
    }

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenSCManagerW(string? machine, string? db, uint access);
    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateServiceW(IntPtr manager, string name, string display, uint access,
        uint kind, uint start, uint error, string path, string? group, IntPtr tag, string? depends,
        string? user, string? password);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)] static extern bool StartServiceW(IntPtr svc, uint count, IntPtr args);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool QueryServiceStatus(IntPtr svc, out ServiceStatus status);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool ControlService(IntPtr svc, uint control, out ServiceStatus status);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool DeleteService(IntPtr svc);
    [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr svc);
}
