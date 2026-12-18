using DiagnosticoWin.Core.Localization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using DiagnosticoWin.Core.Monitoring;

namespace DiagnosticoWin.App;

public sealed record PeakRow(string Component, string Value, string When, string Detail);

public sealed record BucketRow(PerfBucket B)
{
    public string Time => B.Start.ToString(L.ShortDateTimeFormat);
    public string Cpu => $"{B.CpuAvg:0} / {B.CpuMax:0}%";
    public string Ram => $"{B.RamMax:0}% ({B.RamMaxGb:0.0} GB)";
    public string Gpu => $"{B.GpuAvg:0} / {B.GpuMax:0}%";
    public string Vram => $"{B.VramMaxGb:0.0} GB";
    public string Disk => $"{B.DiskAvg:0} / {B.DiskMax:0}%";
    public string Net => $"↓{B.NetDownMax:0.0} ↑{B.NetUpMax:0.0}";
    public string Process => B.CpuPeakProcess == "" ? "" : $"{B.CpuPeakProcess} ({B.CpuPeakProcessPct:0}%)";
}

public sealed class PerformanceViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    void Set<T>(ref T f, T v, [CallerMemberName] string? n = null) { if (!EqualityComparer<T>.Default.Equals(f, v)) { f = v; Raise(n); } }

    // ---- ao vivo
    string cpuNow = "–", ramNow = "–", gpuNow = "–", vramNow = "–", diskNow = "–", netNow = "–", topNow = "", liveStatus = L.T("Iniciando a leitura...");
    public string CpuNow { get => cpuNow; set => Set(ref cpuNow, value); }
    public string RamNow { get => ramNow; set => Set(ref ramNow, value); }
    public string GpuNow { get => gpuNow; set => Set(ref gpuNow, value); }
    public string VramNow { get => vramNow; set => Set(ref vramNow, value); }
    public string DiskNow { get => diskNow; set => Set(ref diskNow, value); }
    public string NetNow { get => netNow; set => Set(ref netNow, value); }
    public string TopNow { get => topNow; set => Set(ref topNow, value); }
    public string LiveStatus { get => liveStatus; set => Set(ref liveStatus, value); }

    public void ShowLive(PerfSample s)
    {
        CpuNow = $"{s.Cpu:0}%";
        RamNow = $"{s.Ram:0}%  ·  {s.RamUsedGb:0.0} GB";
        GpuNow = $"{s.Gpu:0}%";
        VramNow = $"{s.VramGb:0.0} GB";
        DiskNow = $"{s.Disk:0}%";
        NetNow = $"↓ {s.NetDownMBs:0.00}  ↑ {s.NetUpMBs:0.00} MB/s";
        TopNow = L.T("Agora: mais CPU = {0} ({1:0}%) · mais RAM = {2} ({3:0.0} GB)", s.TopCpuProcess ?? "?", s.TopCpuProcessPct, s.TopRamProcess ?? "?", s.TopRamProcessGb);
        LiveStatus = L.T("Atualizado às {0} · leitura a cada 5 s · resumo gravado a cada 5 min (média e pico) · guarda 10 dias", s.Time.ToString("HH:mm:ss"));
    }

    // ---- histórico
    public List<Option> Periods { get; } = new[] { "Últimas 3 horas", "Últimas 24 horas", "Últimos 3 dias", "Últimos 10 dias" }.Select(k => new Option(k, L.T(k))).ToList();
    public List<Option> Metrics { get; } = new[] { "CPU", "RAM", "GPU", "Memória de vídeo", "Disco", "Rede (download)", "Rede (upload)" }.Select(k => new Option(k, L.T(k))).ToList();

    string period = "Últimas 24 horas";
    public string Period { get => period; set { Set(ref period, value); PeriodChanged?.Invoke(); } }
    public event Action? PeriodChanged;

    string metric = "CPU";
    public string Metric { get => metric; set => Set(ref metric, value); }

    public TimeSpan PeriodSpan => Period switch
    {
        "Últimas 3 horas" => TimeSpan.FromHours(3),
        "Últimos 3 dias" => TimeSpan.FromDays(3),
        "Últimos 10 dias" => TimeSpan.FromDays(10),
        _ => TimeSpan.FromHours(24)
    };

    IReadOnlyList<PerfBucket> buckets = Array.Empty<PerfBucket>();
    public IReadOnlyList<PerfBucket> Buckets { get => buckets; private set => Set(ref buckets, value); }
    List<PeakRow> peaks = new();
    public List<PeakRow> Peaks { get => peaks; private set => Set(ref peaks, value); }
    List<BucketRow> rows = new();
    public List<BucketRow> Rows { get => rows; private set => Set(ref rows, value); }

    public void SetHistory(List<PerfBucket> list)
    {
        Buckets = list;
        Rows = list.AsEnumerable().Reverse().Select(b => new BucketRow(b)).ToList();
        var p = new List<PeakRow>();
        if (list.Count > 0)
        {
            PerfBucket By(Func<PerfBucket, double> f) => list.OrderByDescending(f).First();
            string W(PerfBucket b) => b.Start.ToString(L.ShortDateTimeFormat);
            var c = By(b => b.CpuMax); p.Add(new("CPU", $"{c.CpuMax:0}%", W(c), c.CpuPeakProcess == "" ? "" : L.T("programa que mais usava: {0} ({1:0}%)", c.CpuPeakProcess, c.CpuPeakProcessPct)));
            var r = By(b => b.RamMax); p.Add(new("RAM", $"{r.RamMax:0}% ({r.RamMaxGb:0.0} GB)", W(r), r.RamPeakProcess == "" ? "" : L.T("maior programa: {0} ({1:0.0} GB)", r.RamPeakProcess, r.RamPeakProcessGb)));
            var g = By(b => b.GpuMax); p.Add(new("GPU", $"{g.GpuMax:0}%", W(g), L.T("CPU nesse momento: {0:0}% · programa: {1}", g.CpuMax, g.CpuPeakProcess)));
            var v = By(b => b.VramMaxGb); p.Add(new(L.T("Memória de vídeo"), $"{v.VramMaxGb:0.0} GB", W(v), ""));
            var d = By(b => b.DiskMax); p.Add(new(L.T("Disco"), $"{d.DiskMax:0}%", W(d), ""));
            var n = By(b => b.NetDownMax); p.Add(new(L.T("Rede (download)"), $"{n.NetDownMax:0.0} MB/s", W(n), $"≈ {n.NetDownMax * 8:0} Mbps"));
            var u = By(b => b.NetUpMax); p.Add(new(L.T("Rede (upload)"), $"{u.NetUpMax:0.0} MB/s", W(u), $"≈ {u.NetUpMax * 8:0} Mbps"));
        }
        Peaks = p;
        Raise(nameof(HasHistory));
    }

    public bool HasHistory => Buckets.Count > 0;
}
