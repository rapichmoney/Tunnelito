using System.Runtime.InteropServices;

namespace Tunnelito;

// The driver creates filters from a second WFP session. Its sublayers must
// be shared, non-persistent, with per-run keys and explicit teardown.
internal sealed class MullvadLayers : IDisposable
{
    internal Guid Baseline { get; } = Guid.NewGuid();
    internal Guid Dns { get; } = Guid.NewGuid();
    IntPtr engine;
    readonly Stack<Guid> owned = new();

    internal void Open()
    {
        Check(FwpmEngineOpen0(null, 10, IntPtr.Zero, IntPtr.Zero, out engine));
        foreach (var id in new[] { Baseline, Dns })
        {
            var layer = new SubLayer { Key = id, Name = "Tunnelito · Mullvad", Weight = 0xff00 };
            Check(FwpmSubLayerAdd0(engine, ref layer, IntPtr.Zero));
            owned.Push(id);
        }
    }

    public void Dispose()
    {
        if (engine == IntPtr.Zero) return;
        uint error = 0;
        while (owned.TryPop(out Guid id))
        {
            var result = FwpmSubLayerDeleteByKey0(engine, ref id);
            if (result != 0 && result != 0x80320007) error = result;
        }
        var close = FwpmEngineClose0(engine);
        engine = IntPtr.Zero;
        Check(error == 0 ? close : error);
    }

    static void Check(uint code)
    {
        if (code != 0) throw new InvalidOperationException($"Не удалось изменить подуровень WFP. Код 0x{code:X8}.");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SubLayer
    {
        public Guid Key;
        public string Name;
        public IntPtr Description;
        public ushort Flags;
        public IntPtr Provider;
        public uint Size;
        public IntPtr Data;
        public ushort Weight;
    }

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint FwpmEngineOpen0(string? server, uint auth, IntPtr identity, IntPtr session, out IntPtr engine);
    [DllImport("fwpuclnt.dll", ExactSpelling = true)]
    static extern uint FwpmSubLayerAdd0(IntPtr engine, ref SubLayer layer, IntPtr sd);
    [DllImport("fwpuclnt.dll", ExactSpelling = true)]
    static extern uint FwpmSubLayerDeleteByKey0(IntPtr engine, ref Guid key);
    [DllImport("fwpuclnt.dll", ExactSpelling = true)] static extern uint FwpmEngineClose0(IntPtr engine);
}
