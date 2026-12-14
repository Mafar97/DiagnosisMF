namespace DiagnosticoWin.Core.Models;

public sealed record LoadedDriver(string Name, ulong Base, uint Size, uint TimeDateStamp)
{
    public bool Contains(ulong address) => address >= Base && address < Base + Size;
    /// <summary>Data de compilação. Drivers modernos (builds reproduzíveis) guardam um hash nesse campo em vez de uma data, então datas impossíveis são descartadas.</summary>
    public DateTime? BuildDate
    {
        get
        {
            if (TimeDateStamp == 0) return null;
            var d = DateTimeOffset.FromUnixTimeSeconds(TimeDateStamp).UtcDateTime;
            return d.Year < 2000 || d > DateTime.UtcNow.AddDays(2) ? null : d;
        }
    }
}

public sealed class DumpAnalysis
{
    public required string FilePath { get; init; }
    public DateTime FileTime { get; init; }
    public bool Is64Bit { get; init; }
    public uint BugCheckCode { get; init; }
    public ulong[] Parameters { get; init; } = new ulong[4];
    public string DumpKind { get; init; } = "desconhecido";
    public List<LoadedDriver> Drivers { get; init; } = new();

    /// <summary>Driver suspeito e como ele foi encontrado.</summary>
    public string? SuspectDriver { get; set; }
    public string? SuspectReason { get; set; }
    public string? Error { get; set; }

    public string BugCheckHex => $"0x{BugCheckCode:X8}";
}
