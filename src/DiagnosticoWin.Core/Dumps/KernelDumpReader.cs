using DiagnosticoWin.Core.Localization;
using System.Buffers.Binary;
using System.Text;
using DiagnosticoWin.Core.Models;
using DiagnosticoWin.Core.Rules;

namespace DiagnosticoWin.Core.Dumps;

/// <summary>
/// Lê minidumps do kernel (C:\Windows\Minidump\*.dmp e LiveKernelReports) sem depender do WinDbg.
/// Extrai o código da tela azul, os parâmetros e, nos dumps de triagem de 64 bits, a lista de drivers
/// carregados e a pilha de chamadas, para apontar o driver mais provável.
/// É uma análise heurística (um "!analyze" simplificado), não substitui o WinDbg em casos difíceis.
/// </summary>
public static class KernelDumpReader
{
    const int Header64Size = 0x2000;
    const int DumpTypeOffset64 = 0xF98;
    const uint DumpTypeTriage = 4;
    const ulong KernelSpaceStart = 0xFFFF800000000000UL;

    public static DumpAnalysis Read(string path, KnowledgeBase? kb = null)
    {
        var bytes = ReadAllBytesShared(path);
        var fileTime = File.GetLastWriteTime(path);
        return Parse(bytes, path, fileTime, kb);
    }

    static byte[] ReadAllBytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Minidumps têm poucos MB; dumps completos podem ter GB: lemos só o começo deles.
        long len = Math.Min(fs.Length, 64L * 1024 * 1024);
        var buf = new byte[len];
        fs.ReadExactly(buf);
        return buf;
    }

    public static DumpAnalysis Parse(byte[] d, string path, DateTime fileTime, KnowledgeBase? kb = null)
    {
        if (d.Length < 0x1000)
            return new DumpAnalysis { FilePath = path, FileTime = fileTime, Error = L.T("Arquivo pequeno demais para ser um dump.") };

        string sig = Encoding.ASCII.GetString(d, 0, 8);
        if (sig == "PAGEDU64")
            return Parse64(d, path, fileTime, kb);
        if (sig == "PAGEDUMP")
        {
            // 32 bits: só o código e os parâmetros.
            var p = new ulong[4];
            for (int i = 0; i < 4; i++) p[i] = U32(d, 0x24 + i * 4);
            return new DumpAnalysis { FilePath = path, FileTime = fileTime, Is64Bit = false, BugCheckCode = U32(d, 0x20), Parameters = p, DumpKind = L.T("32 bits") };
        }
        if (sig.StartsWith("MDMP"))
            return new DumpAnalysis { FilePath = path, FileTime = fileTime, Error = L.T("Dump de programa (modo usuário), não de tela azul.") };

        return new DumpAnalysis { FilePath = path, FileTime = fileTime, Error = L.T("Formato de dump não reconhecido.") };
    }

    static DumpAnalysis Parse64(byte[] d, string path, DateTime fileTime, KnowledgeBase? kb)
    {
        uint code = U32(d, 0x38);
        var p = new ulong[4];
        for (int i = 0; i < 4; i++) p[i] = U64(d, 0x40 + i * 8);
        uint dumpType = U32(d, DumpTypeOffset64);

        var a = new DumpAnalysis
        {
            FilePath = path,
            FileTime = fileTime,
            Is64Bit = true,
            BugCheckCode = code,
            Parameters = p,
            DumpKind = dumpType switch { 1 => L.T("completo"), 2 => "kernel", 4 => L.T("minidump (triagem)"), 5 => "bitmap", _ => L.T("tipo {0}", dumpType) }
        };

        if (dumpType != DumpTypeTriage || d.Length < Header64Size + 0x80)
            return a;

        try
        {
            int t = Header64Size; // TRIAGE_DUMP64
            uint contextOffset = U32(d, t + 0x0C);
            uint exceptionOffset = U32(d, t + 0x10);
            uint callStackOffset = U32(d, t + 0x28);
            uint sizeOfCallStack = U32(d, t + 0x2C);
            uint driverListOffset = U32(d, t + 0x30);
            uint driverCount = U32(d, t + 0x34);

            a.Drivers.AddRange(ReadDrivers(d, driverListOffset, driverCount));

            FindSuspect(a, d, contextOffset, exceptionOffset, callStackOffset, sizeOfCallStack, kb);
        }
        catch (Exception ex)
        {
            a.Error = L.T("Não foi possível ler a lista de drivers: {0}", ex.Message);
        }
        return a;
    }

    /// <summary>
    /// Lê DUMP_DRIVER_ENTRY64[]. O layout esperado é { ULONG NameOffset; pad; KLDR_DATA_TABLE_ENTRY64 } (0x90 bytes),
    /// mas validamos algumas variações e só aceitamos um layout em que todas as entradas façam sentido.
    /// </summary>
    static List<LoadedDriver> ReadDrivers(byte[] d, uint listOffset, uint count)
    {
        var result = new List<LoadedDriver>();
        if (count == 0 || count > 2000 || listOffset == 0 || listOffset >= d.Length) return result;

        int[] ldrStarts = { 8, 4 };
        int[] strides = { 0x90, 0x88, 0x98, 0xA0, 0x8C };
        foreach (int ldr in ldrStarts)
        foreach (int stride in strides)
        {
            var list = new List<LoadedDriver>();
            bool ok = true;
            for (int i = 0; i < count && ok; i++)
            {
                long e = listOffset + (long)i * stride;
                if (e + ldr + 0x88 > d.Length) { ok = false; break; }
                uint nameOff = U32(d, (int)e);
                ulong dllBase = U64(d, (int)(e + ldr + 0x30));
                uint size = U32(d, (int)(e + ldr + 0x40));
                uint stamp = U32(d, (int)(e + ldr + 0x80));
                string? name = ReadDumpString(d, nameOff);
                if (name is null || dllBase < KernelSpaceStart || size < 0x1000 || size > 0x20000000) { ok = false; break; }
                list.Add(new LoadedDriver(name, dllBase, size, stamp));
            }
            if (ok && list.Count == count) return list;
        }
        return result;
    }

    /// <summary>DUMP_STRING { ULONG Length (em caracteres); WCHAR Buffer[] }.</summary>
    static string? ReadDumpString(byte[] d, uint offset)
    {
        if (offset == 0 || offset + 4 > d.Length) return null;
        uint len = U32(d, (int)offset);
        if (len == 0 || len > 260 || offset + 4 + len * 2 > d.Length) return null;
        var s = Encoding.Unicode.GetString(d, (int)offset + 4, (int)len * 2);
        foreach (char c in s)
            if (c < 0x20 || c > 0x7E) return null;
        return s.Contains('.') ? s : null;
    }

    static void FindSuspect(DumpAnalysis a, byte[] d, uint contextOffset, uint exceptionOffset,
        uint callStackOffset, uint sizeOfCallStack, KnowledgeBase? kb)
    {
        if (a.Drivers.Count == 0) return;
        kb ??= KnowledgeBase.Default;

        LoadedDriver? Find(ulong addr) => addr >= KernelSpaceStart ? a.Drivers.FirstOrDefault(x => x.Contains(addr)) : null;

        // Telas azuis de vídeo: o próprio código já diz que foi o driver gráfico.
        if (a.BugCheckCode is 0x116 or 0x117 or 0x119 or 0x141 or 0x10E or 0x193 or 0x1B0 or 0x1B8)
        {
            var gpu = a.Drivers.FirstOrDefault(x => kb.FindModule(x.Name)?.Kind == "video" && !kb.IsCoreModule(x.Name));
            if (gpu != null) { a.SuspectDriver = gpu.Name; a.SuspectReason = L.T("o código da tela azul é de falha do driver de vídeo"); return; }
        }

        var evidence = new List<(LoadedDriver drv, string why)>();
        for (int i = 0; i < 4; i++)
            if (Find(a.Parameters[i]) is { } m) evidence.Add((m, L.T("o parâmetro {0} da tela azul aponta para dentro dele", i + 1)));

        if (exceptionOffset != 0 && exceptionOffset + 0x18 <= d.Length && Find(U64(d, (int)exceptionOffset + 0x10)) is { } ex)
            evidence.Add((ex, L.T("o endereço da exceção está dentro dele")));

        if (contextOffset != 0 && contextOffset + 0x100 <= d.Length && Find(U64(d, (int)contextOffset + 0xF8)) is { } rip)
            evidence.Add((rip, L.T("a instrução que falhou estava nele")));

        if (callStackOffset != 0 && sizeOfCallStack > 0)
        {
            long end = Math.Min((long)callStackOffset + sizeOfCallStack, d.Length);
            for (long o = callStackOffset; o + 8 <= end; o += 8)
                if (Find(U64(d, (int)o)) is { } s)
                    evidence.Add((s, L.T("ele aparece na pilha de chamadas no momento da falha")));
        }

        // Prioridade: drivers de terceiros (não fazem parte do núcleo do Windows) primeiro.
        var third = evidence.FirstOrDefault(e => !kb.IsCoreModule(e.drv.Name));
        if (third.drv != null) { a.SuspectDriver = third.drv.Name; a.SuspectReason = third.why; return; }

        var core = evidence.FirstOrDefault(e => !kb.IsKernelItself(e.drv.Name));
        if (core.drv != null) { a.SuspectDriver = core.drv.Name; a.SuspectReason = core.why + L.T(" (componente do Windows; o causador real pode ser outro driver)"); }
    }

    static uint U32(byte[] d, int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o, 4));
    static ulong U64(byte[] d, int o) => BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(o, 8));
}
