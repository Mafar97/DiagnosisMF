using System.Buffers.Binary;
using System.Text;
using DiagnosticoWin.Core.Dumps;

namespace DiagnosticoWin.Tests;

public class DumpReaderTests
{
    /// <summary>Monta um minidump de triagem x64 sintético com a estrutura documentada (DUMP_HEADER64 + TRIAGE_DUMP64).</summary>
    internal static byte[] BuildTriageDump(uint code, ulong[] prms, (string name, ulong @base, uint size)[] drivers, ulong[] stack, ulong rip = 0)
    {
        var d = new byte[0x10000];
        Encoding.ASCII.GetBytes("PAGEDU64").CopyTo(d, 0);
        W32(d, 0x38, code);
        for (int i = 0; i < 4; i++) W64(d, 0x40 + i * 8, prms[i]);
        W32(d, 0xF98, 4); // DUMP_TYPE_TRIAGE

        const int t = 0x2000;
        int ctx = 0x3000, stackOff = 0x4000, drvList = 0x5000, pool = 0x8000;
        W32(d, t + 0x0C, (uint)ctx);
        W64(d, ctx + 0xF8, rip);
        W32(d, t + 0x28, (uint)stackOff);
        W32(d, t + 0x2C, (uint)(stack.Length * 8));
        for (int i = 0; i < stack.Length; i++) W64(d, stackOff + i * 8, stack[i]);
        W32(d, t + 0x30, (uint)drvList);
        W32(d, t + 0x34, (uint)drivers.Length);
        int p = pool;
        for (int i = 0; i < drivers.Length; i++)
        {
            int e = drvList + i * 0x90;
            W32(d, e, (uint)p);
            W64(d, e + 8 + 0x30, drivers[i].@base);
            W32(d, e + 8 + 0x40, drivers[i].size);
            W32(d, e + 8 + 0x80, 1600000000);
            W32(d, p, (uint)drivers[i].name.Length);
            Encoding.Unicode.GetBytes(drivers[i].name).CopyTo(d, p + 4);
            p += 4 + drivers[i].name.Length * 2 + 2;
            p = (p + 7) & ~7;
        }
        return d;
    }

    static void W32(byte[] d, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(o), v);
    static void W64(byte[] d, int o, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(d.AsSpan(o), v);

    static readonly (string, ulong, uint)[] Drivers =
    {
        ("ntoskrnl.exe", 0xFFFFF80000000000, 0x1000000),
        ("hal.dll",      0xFFFFF80001000000, 0x100000),
        ("ndis.sys",     0xFFFFF80002000000, 0x100000),
        ("rt640x64.sys", 0xFFFFF80003000000, 0x80000),
        ("nvlddmkm.sys", 0xFFFFF80004000000, 0x4000000),
    };

    [Fact]
    public void Reads_bugcheck_and_driver_list()
    {
        var bytes = BuildTriageDump(0xD1, new ulong[] { 0x10, 2, 0, 0xFFFFF80003001234 }, Drivers, Array.Empty<ulong>());
        var a = KernelDumpReader.Parse(bytes, "x.dmp", DateTime.Now);
        Assert.Null(a.Error);
        Assert.Equal(0xD1u, a.BugCheckCode);
        Assert.Equal(5, a.Drivers.Count);
        Assert.Equal("rt640x64.sys", a.SuspectDriver);
        Assert.Contains("parâmetro 4", a.SuspectReason);
    }

    [Fact]
    public void Prefers_third_party_driver_found_on_stack_over_windows_core()
    {
        var stack = new ulong[] { 0x1234, 0xFFFFF80000001000, 0xFFFFF80002000500, 0xFFFFF80003000999, 0xFFFFF80000002000 };
        var bytes = BuildTriageDump(0x3B, new ulong[] { 0xC0000005, 0, 0, 0 }, Drivers, stack, rip: 0xFFFFF80000005000);
        var a = KernelDumpReader.Parse(bytes, "x.dmp", DateTime.Now);
        Assert.Equal("rt640x64.sys", a.SuspectDriver);
    }

    [Fact]
    public void Video_bugcheck_points_to_gpu_driver()
    {
        var bytes = BuildTriageDump(0x116, new ulong[] { 0xFFFFE00000001000, 0, 0, 0 }, Drivers, Array.Empty<ulong>());
        var a = KernelDumpReader.Parse(bytes, "x.dmp", DateTime.Now);
        Assert.Equal("nvlddmkm.sys", a.SuspectDriver);
    }

    [Fact]
    public void Only_core_modules_gives_low_confidence_suspect_not_the_kernel()
    {
        var stack = new ulong[] { 0xFFFFF80000001000, 0xFFFFF80002000500 };
        var bytes = BuildTriageDump(0x50, new ulong[] { 0, 0, 0, 0 }, Drivers, stack);
        var a = KernelDumpReader.Parse(bytes, "x.dmp", DateTime.Now);
        Assert.Equal("ndis.sys", a.SuspectDriver);
        Assert.Contains("componente do Windows", a.SuspectReason);
    }

    [Fact]
    public void Rejects_user_mode_and_garbage()
    {
        var mdmp = new byte[0x2000]; Encoding.ASCII.GetBytes("MDMP").CopyTo(mdmp, 0);
        Assert.NotNull(KernelDumpReader.Parse(mdmp, "a.dmp", DateTime.Now).Error);
        Assert.NotNull(KernelDumpReader.Parse(new byte[0x2000], "b.dmp", DateTime.Now).Error);
        Assert.NotNull(KernelDumpReader.Parse(new byte[10], "c.dmp", DateTime.Now).Error);
    }

    [Fact]
    public void Corrupted_driver_list_does_not_throw()
    {
        var bytes = BuildTriageDump(0xD1, new ulong[] { 0, 0, 0, 0 }, Drivers, Array.Empty<ulong>());
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x2000 + 0x34), 9999); // DriverCount absurdo
        var a = KernelDumpReader.Parse(bytes, "x.dmp", DateTime.Now);
        Assert.Equal(0xD1u, a.BugCheckCode);
        Assert.Null(a.SuspectDriver);
    }
}
