using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.IO;

namespace Tunnelito;

// x64 layout in win-split-tunnel/src/defs/process.h. Windows reports process
// images in NT form. Resolve the file object, including mount points, first.
internal static class MullvadProcessTable
{
    internal static string Image(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Нужен полный путь к локальному EXE.", nameof(path));
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var name = new StringBuilder(32768);
        uint n = GetFinalPathNameByHandleW(file, name, (uint)name.Capacity, 2 /* VOLUME_NAME_NT */);
        if (n == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (n >= name.Capacity || !name.ToString().StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь к EXE не относится к локальному тому Windows.");
        return name.ToString();
    }

    internal sealed record Entry(uint Pid, uint Parent, long Born, string Image);

    internal static byte[] Snapshot()
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var row = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (!Process32FirstW(snapshot, ref row)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var rows = new List<Entry>();
        var path = new StringBuilder(32768);
        do
        {
            if (row.Pid == 0) continue;
            using var process = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, row.Pid);
            if (process.IsInvalid) continue;
            if (!GetProcessTimes(process, out long born, out _, out _, out _)) born = 0;
            uint n = (uint)path.Capacity;
            path.Clear();
            var name = QueryFullProcessImageNameW(process, 1 /* PROCESS_NAME_NATIVE */, path, ref n)
                ? path.ToString() : "";
            rows.Add(new Entry(row.Pid, row.Parent, born, name));
        } while (Process32NextW(snapshot, ref row));
        if (Marshal.GetLastWin32Error() != 18) throw new Win32Exception(Marshal.GetLastWin32Error());
        return Encode(rows);
    }

    internal static byte[] Encode(IReadOnlyCollection<Entry> rows)
    {
        if (rows.Count == 0 || !Environment.Is64BitProcess) throw new InvalidOperationException("Нужна таблица процессов Windows x64.");
        var ids = rows.ToDictionary(row => row.Pid);
        int start = checked(16 + 32 * rows.Count);
        var bytes = new byte[checked(start + rows.Sum(r => checked(2 * r.Image.Length)))];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, (ulong)rows.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), (ulong)bytes.Length);
        int offset = 0, index = 0;
        foreach (var row in rows)
        {
            var entry = bytes.AsSpan(16 + index++ * 32, 32);
            BinaryPrimitives.WriteUInt64LittleEndian(entry, row.Pid);
            if (ids.TryGetValue(row.Parent, out var parent) && parent.Born > 0 && parent.Born < row.Born)
                BinaryPrimitives.WriteUInt64LittleEndian(entry[8..], row.Parent);
            if (row.Image.Length == 0) continue;
            int n = checked((ushort)(row.Image.Length * 2));
            BinaryPrimitives.WriteUInt64LittleEndian(entry[16..], (ulong)offset);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[24..], (ushort)n);
            Encoding.Unicode.GetBytes(row.Image, bytes.AsSpan(start + offset, n));
            offset += n;
        }
        return bytes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size, Usage, Pid;
        public UIntPtr HeapId;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder name, uint size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)] static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry row);
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)] static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry row);
    [DllImport("kernel32.dll", SetLastError = true)] static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint n);
}
