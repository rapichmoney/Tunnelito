using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tunnelito;

// IOCTL numbers and x64 layouts are defined in the signed Mullvad driver's public.h.
internal sealed class MullvadSplitDevice : IDisposable
{
    readonly SafeFileHandle handle;

    internal MullvadSplitDevice()
    {
        handle = CreateFileW(@"\\.\MULLVADSPLITTUNNEL", 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (!handle.IsInvalid) return;
        var error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(error, "Windows не открыла устройство Mullvad. Код " + error);
    }

    internal ulong ReadState()
    {
        var buffer = new byte[8];
        if (Send(9, null, buffer) != buffer.Length) throw new InvalidDataException("Mullvad вернул неверный размер состояния.");
        return BinaryPrimitives.ReadUInt64LittleEndian(buffer);
    }

    internal void Expect(ulong expected)
    {
        var actual = ReadState();
        if (actual != expected) throw new InvalidOperationException($"Состояние драйвера Mullvad {actual}, ожидалось {expected}.");
    }

    internal void Initialize(Guid baseline, Guid dns)
    {
        Expect(1);
        Send(1, [.. baseline.ToByteArray(), .. dns.ToByteArray()], null);
        Expect(2);
        Send(3, MullvadProcessTable.Snapshot(), null);
        Expect(3);
    }

    internal void SetImages(IEnumerable<string> paths) =>
        Send(6, MullvadSplitConfiguration.Encode(paths), null);

    // ST_IP_ADDRESSES in the pinned driver's ipaddr.h: two IN_ADDR, then two IN6_ADDR.
    internal static byte[] AddressBuffer(IPAddress tunnel, IPAddress physical, IPAddress? tunnel6, IPAddress? physical6)
    {
        if (tunnel.Equals(physical) || tunnel.GetAddressBytes().Length != 4 || physical.GetAddressBytes().Length != 4 ||
            tunnel.Equals(IPAddress.Any) || physical.Equals(IPAddress.Any))
            throw new InvalidOperationException("Нужны разные IPv4-адреса TUN и сетевого адаптера.");
        if (physical6 != null && (tunnel6 == null || physical6.Equals(tunnel6)) ||
            new[] { tunnel6, physical6 }.OfType<IPAddress>().Any(ip => MullvadInterfaces.SelectV6([ip]) == null))
            throw new InvalidOperationException("Проверь IPv6-адреса TUN и сетевого адаптера.");
        byte[] addresses = new byte[40];
        tunnel.GetAddressBytes().CopyTo(addresses, 0);
        physical.GetAddressBytes().CopyTo(addresses, 4);
        tunnel6?.GetAddressBytes().CopyTo(addresses, 8);
        physical6?.GetAddressBytes().CopyTo(addresses, 24);
        return addresses;
    }

    internal void Bind(IPAddress tunnel, IPAddress physical, IPAddress? tunnel6, IPAddress? physical6)
    {
        var addresses = AddressBuffer(tunnel, physical, tunnel6, physical6);
        Send(4, addresses, null);
        Expect(4);
        var actual = new byte[40];
        if (Send(5, null, actual) != 40 || !addresses.SequenceEqual(actual))
            throw new InvalidOperationException("Драйвер вернул другие адреса интерфейсов.");
    }

    internal (bool Split, string Image) Query(int pid)
    {
        var result = new byte[65568];
        var got = Send(10, BitConverter.GetBytes(checked((ulong)pid)), result);
        if (got < 20 || BinaryPrimitives.ReadUInt64LittleEndian(result) != (ulong)pid)
            throw new InvalidDataException("Драйвер не подтвердил PID.");
        var length = BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(18));
        if (20 + length > got || (length & 1) != 0) throw new InvalidDataException("Некорректная запись процесса.");
        return (result[16] != 0, Encoding.Unicode.GetString(result, 20, length));
    }

    internal void Reset()
    {
        if (ReadState() != 1) Send(11, null, null);
        Expect(1);
    }

    uint Send(uint function, byte[]? input, byte[]? output)
    {
        uint code = (0x8000u << 16) | (function << 2) | (function == 11 ? 3u : 0u);
        if (!DeviceIoControl(handle, code, input, (uint)(input?.Length ?? 0),
            output, (uint)(output?.Length ?? 0), out var bytes, IntPtr.Zero))
        {
            var error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, $"Mullvad, операция {function}. Код Windows {error}.");
        }
        return bytes;
    }

    public void Dispose() => handle.Dispose();

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, uint inputSize,
        [Out] byte[]? output, uint outputSize, out uint bytes, IntPtr overlapped);
}
