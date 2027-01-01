using System.Buffers.Binary;
using System.Text;

namespace Tunnelito;

/// <summary>Encodes the x64 configuration payload accepted by the Mullvad split tunnel driver.</summary>
internal static class MullvadSplitConfiguration
{
    const int HeaderSize = 16;
    const int EntrySize = 16;

    internal static byte[] Encode(IEnumerable<string> devicePaths)
    {
        var paths = devicePaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var names = new byte[paths.Length][];
        var stringBytes = 0;
        for (var i = 0; i < paths.Length; i++)
        {
            var path = paths[i];
            if (!path.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase) ||
                !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.Contains('\0'))
                throw new ArgumentException("Expected an NT device path to an executable.", nameof(devicePaths));
            names[i] = Encoding.Unicode.GetBytes(path);
            if (names[i].Length > ushort.MaxValue)
                throw new ArgumentException("Executable path exceeds the driver field size.", nameof(devicePaths));
            stringBytes = checked(stringBytes + names[i].Length);
        }

        var start = checked(HeaderSize + paths.Length * EntrySize);
        var buffer = new byte[checked(start + stringBytes)];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, (ulong)paths.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(8), (ulong)buffer.Length);
        var offset = 0;
        for (var i = 0; i < names.Length; i++)
        {
            var entry = buffer.AsSpan(HeaderSize + i * EntrySize, EntrySize);
            BinaryPrimitives.WriteUInt64LittleEndian(entry, (ulong)offset);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], (ushort)names[i].Length);
            names[i].CopyTo(buffer.AsSpan(start + offset));
            offset += names[i].Length;
        }
        return buffer;
    }
}
