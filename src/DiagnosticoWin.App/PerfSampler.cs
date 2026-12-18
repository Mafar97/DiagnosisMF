using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using DiagnosticoWin.Core.Monitoring;

namespace DiagnosticoWin.App;

/// <summary>
/// Lê CPU, RAM, GPU, memória de vídeo, disco e rede pelos contadores de desempenho do Windows
/// (os mesmos do Gerenciador de Tarefas), mais o programa que mais usa CPU e RAM.
/// </summary>
public sealed class PerfSampler : IDisposable
{
    public event Action<PerfSample>? Sampled;
    public string? LastError { get; private set; }

    readonly Timer timer;
    readonly TimeSpan interval;
    PerformanceCounter? cpu, diskIdle;
    readonly RateCategory gpuEngine = new("GPU Engine", "Utilization Percentage");
    readonly RateCategory netDown = new("Network Interface", "Bytes Received/sec");
    readonly RateCategory netUp = new("Network Interface", "Bytes Sent/sec");
    readonly Dictionary<int, (TimeSpan cpu, string name)> lastProcCpu = new();
    DateTime lastProcTime;
    int busy;

    public PerfSampler(TimeSpan interval)
    {
        this.interval = interval;
        cpu = TryCounter("Processor Information", "% Processor Utility", "_Total") ?? TryCounter("Processor", "% Processor Time", "_Total");
        diskIdle = TryCounter("PhysicalDisk", "% Idle Time", "_Total");
        timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start() => timer.Change(TimeSpan.FromSeconds(1), interval);

    static PerformanceCounter? TryCounter(string cat, string counter, string inst)
    {
        try { var c = new PerformanceCounter(cat, counter, inst, readOnly: true); c.NextValue(); return c; }
        catch { return null; }
    }

    void Tick()
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return; // leitura anterior ainda rodando
        try
        {
            var now = DateTime.Now;
            double cpuPct = Clamp(Safe(() => cpu?.NextValue() ?? 0));
            double disk = diskIdle == null ? 0 : Clamp(100 - Safe(() => diskIdle.NextValue()));
            var (ramPct, ramUsedGb) = Memory();

            // GPU: soma por placa + tipo de motor (3D, vídeo, cópia...) e pega o maior, como o Gerenciador de Tarefas.
            double gpu = 0;
            var engines = gpuEngine.Read();
            if (engines.Count > 0)
                gpu = Clamp(engines.GroupBy(kv => GpuKey(kv.Key)).Select(g => g.Sum(x => x.Value)).DefaultIfEmpty(0).Max());

            double vramGb = Safe(() => ReadRawSum("GPU Adapter Memory", "Dedicated Usage")) / 1024 / 1024 / 1024;
            double down = netDown.Read().Where(kv => !IsVirtualNic(kv.Key)).Sum(kv => kv.Value) / 1024 / 1024;
            double up = netUp.Read().Where(kv => !IsVirtualNic(kv.Key)).Sum(kv => kv.Value) / 1024 / 1024;

            var (topCpu, topCpuPct, topRam, topRamGb) = Processes(now);

            Sampled?.Invoke(new PerfSample
            {
                Time = now, Cpu = cpuPct, Ram = ramPct, RamUsedGb = ramUsedGb, Gpu = gpu, VramGb = vramGb, Disk = disk,
                NetDownMBs = down, NetUpMBs = up,
                TopCpuProcess = topCpu, TopCpuProcessPct = topCpuPct, TopRamProcess = topRam, TopRamProcessGb = topRamGb
            });
            LastError = null;
        }
        catch (Exception ex) { LastError = ex.Message; }
        finally { Interlocked.Exchange(ref busy, 0); }
    }

    static string GpuKey(string instance)
    {
        // pid_1234_luid_0x00000000_0x0000D1F2_phys_0_eng_0_engtype_3D -> luid_..._engtype_3D
        int l = instance.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
        int phys = instance.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
        int t = instance.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        if (l < 0 || t < 0) return instance;
        string luid = phys > l ? instance[l..phys] : instance[l..];
        return luid + "|" + instance[t..];
    }

    static bool IsVirtualNic(string name) =>
        name.Contains("Loopback", StringComparison.OrdinalIgnoreCase) || name.Contains("isatap", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Teredo", StringComparison.OrdinalIgnoreCase);

    static double ReadRawSum(string category, string counter)
    {
        var data = new PerformanceCounterCategory(category).ReadCategory();
        if (!data.Contains(counter)) return 0;
        double sum = 0;
        foreach (InstanceData d in data[counter].Values) sum += d.RawValue;
        return sum;
    }

    (string? topCpu, double topCpuPct, string? topRam, double topRamGb) Processes(DateTime now)
    {
        var procs = Process.GetProcesses();
        double elapsed = (now - lastProcTime).TotalSeconds;
        var cpuByName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var ramByName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var current = new Dictionary<int, (TimeSpan, string)>();
        foreach (var p in procs)
        {
            using (p)
            {
                try
                {
                    if (p.Id == 0) continue; // Processo Ocioso do Sistema
                    string name = p.ProcessName;
                    ramByName[name] = ramByName.GetValueOrDefault(name) + p.WorkingSet64;
                    var t = p.TotalProcessorTime;
                    current[p.Id] = (t, name);
                    if (lastProcCpu.TryGetValue(p.Id, out var prev) && prev.name == name && elapsed > 0.5)
                        cpuByName[name] = cpuByName.GetValueOrDefault(name) + (t - prev.cpu).TotalSeconds / elapsed / Environment.ProcessorCount * 100;
                }
                catch { /* processos protegidos não informam o tempo de CPU */ }
            }
        }
        lastProcCpu.Clear();
        foreach (var kv in current) lastProcCpu[kv.Key] = kv.Value;
        lastProcTime = now;

        var c = cpuByName.OrderByDescending(kv => kv.Value).FirstOrDefault();
        var r = ramByName.OrderByDescending(kv => kv.Value).FirstOrDefault();
        return (c.Key, Math.Round(Clamp(c.Value), 1), r.Key, r.Value / 1024.0 / 1024 / 1024);
    }

    static (double pct, double usedGb) Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0);
        double used = (m.ullTotalPhys - m.ullAvailPhys) / 1024.0 / 1024 / 1024;
        return (m.dwMemoryLoad, used);
    }

    static double Clamp(double v) => double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(100, v));
    static double Safe(Func<double> f) { try { return f(); } catch { return 0; } }

    public void Dispose()
    {
        timer.Dispose();
        cpu?.Dispose();
        diskIdle?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    /// <summary>Lê um contador de taxa de todas as instâncias de uma categoria de uma vez (instâncias mudam: ex. GPU por processo).</summary>
    sealed class RateCategory
    {
        readonly string category, counter;
        Dictionary<string, CounterSample> prev = new();
        bool broken;
        public RateCategory(string category, string counter) { this.category = category; this.counter = counter; }

        public Dictionary<string, double> Read()
        {
            var result = new Dictionary<string, double>();
            if (broken) return result;
            try
            {
                var data = new PerformanceCounterCategory(category).ReadCategory();
                if (!data.Contains(counter)) return result;
                var next = new Dictionary<string, CounterSample>();
                foreach (InstanceData d in data[counter].Values)
                {
                    next[d.InstanceName] = d.Sample;
                    if (prev.TryGetValue(d.InstanceName, out var p))
                        result[d.InstanceName] = CounterSample.Calculate(p, d.Sample);
                }
                prev = next;
            }
            catch (InvalidOperationException) { broken = true; } // categoria não existe neste PC (ex.: sem GPU compatível)
            catch { }
            return result;
        }
    }
}
