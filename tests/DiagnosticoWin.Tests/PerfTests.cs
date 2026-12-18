using DiagnosticoWin.Core.Monitoring;

namespace DiagnosticoWin.Tests;

public class PerfTests
{
    static PerfSample S(DateTime t, double cpu, double ram = 50, string proc = "x.exe") =>
        new() { Time = t, Cpu = cpu, Ram = ram, RamUsedGb = ram / 10, Gpu = cpu / 2, Disk = 10, TopCpuProcess = proc, TopCpuProcessPct = cpu };

    [Fact]
    public void Aggregates_avg_and_peak_with_process_and_closes_on_boundary()
    {
        var agg = new PerfAggregator(TimeSpan.FromMinutes(5));
        var t = new DateTime(2026, 12, 18, 10, 0, 0);
        Assert.Null(agg.Add(S(t, 10)));
        Assert.Null(agg.Add(S(t.AddMinutes(1), 90, proc: "jogo.exe")));
        Assert.Null(agg.Add(S(t.AddMinutes(4).AddSeconds(59), 20)));
        var closed = agg.Add(S(t.AddMinutes(5), 5));
        Assert.NotNull(closed);
        Assert.Equal(t, closed!.Start);
        Assert.Equal(3, closed.Samples);
        Assert.Equal(40, closed.CpuAvg, 3);
        Assert.Equal(90, closed.CpuMax);
        Assert.Equal("jogo.exe", closed.CpuPeakProcess);
        Assert.Equal(new DateTime(2026, 12, 18, 10, 5, 0), agg.Current!.Start);
    }

    [Fact]
    public void Store_roundtrip_and_cleanup_keeps_10_days()
    {
        var dir = Path.Combine(Path.GetTempPath(), "perf-" + Guid.NewGuid());
        var store = new PerfStore(dir, 10);
        var now = new DateTime(2026, 12, 18, 12, 0, 0);
        for (int d = 0; d < 15; d++)
            store.Append(new PerfBucket { Start = now.AddDays(-d), Samples = 60, CpuMax = d, CpuPeakProcess = "a;b.exe" });
        var all = store.Load(now.AddDays(-20), now);
        Assert.Equal(15, all.Count);
        Assert.Equal("a,b.exe", all.Last().CpuPeakProcess);
        store.Cleanup(now);
        Assert.Equal(11, store.Load(now.AddDays(-20), now).Count); // hoje + 10 dias
        Directory.Delete(dir, true);
    }
}
