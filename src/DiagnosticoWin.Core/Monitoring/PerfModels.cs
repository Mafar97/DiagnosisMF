using System.Globalization;
using System.Text;

namespace DiagnosticoWin.Core.Monitoring;

/// <summary>Uma leitura instantânea dos componentes (feita a cada poucos segundos).</summary>
public sealed record PerfSample
{
    public DateTime Time { get; init; }
    public double Cpu { get; init; }            // %
    public double Ram { get; init; }            // %
    public double RamUsedGb { get; init; }
    public double Gpu { get; init; }            // % (maior motor da GPU, como no Gerenciador de Tarefas)
    public double VramGb { get; init; }         // memória de vídeo dedicada em uso
    public double Disk { get; init; }           // % de tempo ativo
    public double NetDownMBs { get; init; }     // MB/s
    public double NetUpMBs { get; init; }
    public string? TopCpuProcess { get; init; }
    public double TopCpuProcessPct { get; init; }
    public string? TopRamProcess { get; init; }
    public double TopRamProcessGb { get; init; }
}

/// <summary>Resumo de um intervalo (ex.: 5 minutos): média e pico de cada componente.</summary>
public sealed class PerfBucket
{
    public DateTime Start { get; set; }
    public int Samples { get; set; }
    public double CpuAvg { get; set; }
    public double CpuMax { get; set; }
    public double RamAvg { get; set; }
    public double RamMax { get; set; }
    public double RamMaxGb { get; set; }
    public double GpuAvg { get; set; }
    public double GpuMax { get; set; }
    public double VramMaxGb { get; set; }
    public double DiskAvg { get; set; }
    public double DiskMax { get; set; }
    public double NetDownMax { get; set; }
    public double NetUpMax { get; set; }
    /// <summary>Programa que mais usava CPU no momento do pico de CPU.</summary>
    public string CpuPeakProcess { get; set; } = "";
    public double CpuPeakProcessPct { get; set; }
    /// <summary>Programa que mais usava RAM no momento do pico de RAM.</summary>
    public string RamPeakProcess { get; set; } = "";
    public double RamPeakProcessGb { get; set; }

    public const string CsvHeader =
        "inicio;amostras;cpu_media;cpu_pico;ram_media;ram_pico;ram_pico_gb;gpu_media;gpu_pico;vram_pico_gb;disco_media;disco_pico;rede_down_pico_mbs;rede_up_pico_mbs;cpu_pico_programa;cpu_pico_programa_pct;ram_pico_programa;ram_pico_programa_gb";

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string F(double v) => Math.Round(v, 2).ToString(Inv);
    static string Clean(string s) => s.Replace(";", ",").Replace("\n", " ").Replace("\r", " ");

    public string ToCsv() => string.Join(";",
        Start.ToString("yyyy-MM-dd HH:mm:ss", Inv), Samples.ToString(Inv),
        F(CpuAvg), F(CpuMax), F(RamAvg), F(RamMax), F(RamMaxGb), F(GpuAvg), F(GpuMax), F(VramMaxGb),
        F(DiskAvg), F(DiskMax), F(NetDownMax), F(NetUpMax),
        Clean(CpuPeakProcess), F(CpuPeakProcessPct), Clean(RamPeakProcess), F(RamPeakProcessGb));

    public static PerfBucket? FromCsv(string line)
    {
        var p = line.Split(';');
        if (p.Length < 18 || !DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm:ss", Inv, DateTimeStyles.None, out var t)) return null;
        double D(int i) => double.TryParse(p[i], NumberStyles.Float, Inv, out var v) ? v : 0;
        return new PerfBucket
        {
            Start = t, Samples = (int)D(1), CpuAvg = D(2), CpuMax = D(3), RamAvg = D(4), RamMax = D(5), RamMaxGb = D(6),
            GpuAvg = D(7), GpuMax = D(8), VramMaxGb = D(9), DiskAvg = D(10), DiskMax = D(11), NetDownMax = D(12), NetUpMax = D(13),
            CpuPeakProcess = p[14], CpuPeakProcessPct = D(15), RamPeakProcess = p[16], RamPeakProcessGb = D(17)
        };
    }
}

/// <summary>Junta as leituras em blocos de tamanho fixo (alinhados ao relógio: 10:00, 10:05...).</summary>
public sealed class PerfAggregator
{
    readonly TimeSpan size;
    PerfBucket? current;
    double cpuSum, ramSum, gpuSum, diskSum;

    public PerfAggregator(TimeSpan bucketSize) => size = bucketSize;

    public PerfBucket? Current => current;

    public DateTime BucketStart(DateTime t) => new(t.Ticks - t.Ticks % size.Ticks, t.Kind);

    /// <summary>Adiciona uma leitura. Se ela começa um bloco novo, devolve o bloco anterior, já fechado.</summary>
    public PerfBucket? Add(PerfSample s)
    {
        PerfBucket? closed = null;
        var start = BucketStart(s.Time);
        if (current != null && current.Start != start) closed = Flush();
        if (current == null)
        {
            current = new PerfBucket { Start = start };
            cpuSum = ramSum = gpuSum = diskSum = 0;
        }
        var b = current;
        b.Samples++;
        cpuSum += s.Cpu; ramSum += s.Ram; gpuSum += s.Gpu; diskSum += s.Disk;
        b.CpuAvg = cpuSum / b.Samples; b.RamAvg = ramSum / b.Samples; b.GpuAvg = gpuSum / b.Samples; b.DiskAvg = diskSum / b.Samples;
        if (s.Cpu >= b.CpuMax)
        {
            b.CpuMax = s.Cpu;
            b.CpuPeakProcess = s.TopCpuProcess ?? ""; b.CpuPeakProcessPct = s.TopCpuProcessPct;
        }
        if (s.Ram >= b.RamMax)
        {
            b.RamMax = s.Ram; b.RamMaxGb = s.RamUsedGb;
            b.RamPeakProcess = s.TopRamProcess ?? ""; b.RamPeakProcessGb = s.TopRamProcessGb;
        }
        b.GpuMax = Math.Max(b.GpuMax, s.Gpu);
        b.VramMaxGb = Math.Max(b.VramMaxGb, s.VramGb);
        b.DiskMax = Math.Max(b.DiskMax, s.Disk);
        b.NetDownMax = Math.Max(b.NetDownMax, s.NetDownMBs);
        b.NetUpMax = Math.Max(b.NetUpMax, s.NetUpMBs);
        return closed;
    }

    /// <summary>Fecha o bloco atual (ex.: ao sair do app) e o devolve.</summary>
    public PerfBucket? Flush()
    {
        var b = current;
        current = null;
        return b is { Samples: > 0 } ? b : null;
    }
}

/// <summary>Grava os blocos em um CSV por dia e apaga os mais antigos que o limite.</summary>
public sealed class PerfStore
{
    public string Folder { get; }
    public int KeepDays { get; }

    public PerfStore(string folder, int keepDays = 10)
    {
        Folder = folder;
        KeepDays = keepDays;
        Directory.CreateDirectory(folder);
    }

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiagnosisMF", "desempenho");

    string FileFor(DateTime day) => Path.Combine(Folder, $"{day:yyyy-MM-dd}.csv");

    public void Append(PerfBucket b)
    {
        var f = FileFor(b.Start.Date);
        bool isNew = !File.Exists(f);
        using var w = new StreamWriter(f, append: true, new UTF8Encoding(false));
        if (isNew) w.WriteLine(PerfBucket.CsvHeader);
        w.WriteLine(b.ToCsv());
    }

    public List<PerfBucket> Load(DateTime from, DateTime to)
    {
        var list = new List<PerfBucket>();
        for (var day = from.Date; day <= to.Date; day = day.AddDays(1))
        {
            var f = FileFor(day);
            if (!File.Exists(f)) continue;
            try
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var r = new StreamReader(fs);
                string? line;
                while ((line = r.ReadLine()) != null)
                    if (PerfBucket.FromCsv(line) is { } b && b.Start >= from && b.Start <= to) list.Add(b);
            }
            catch (IOException) { }
        }
        return list.OrderBy(b => b.Start).ToList();
    }

    public void Cleanup(DateTime now)
    {
        var limit = now.Date.AddDays(-KeepDays);
        foreach (var f in Directory.EnumerateFiles(Folder, "*.csv"))
        {
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d < limit)
                try { File.Delete(f); } catch { }
        }
    }
}
