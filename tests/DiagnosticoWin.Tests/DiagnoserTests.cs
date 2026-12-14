using DiagnosticoWin.Core.Analysis;
using DiagnosticoWin.Core.Dumps;
using DiagnosticoWin.Core.Models;
using DiagnosticoWin.Core.Rules;

namespace DiagnosticoWin.Tests;

public class DiagnoserTests
{
    static readonly Diagnoser D = new();
    static readonly DateTime T = new(2026, 12, 14, 9, 0, 0);

    static RawEvent Ev(string log, string provider, int id, DateTime t, params string[] props) =>
        new() { LogName = log, Provider = provider, EventId = id, TimeCreated = t, Level = 2, Properties = props };

    [Fact]
    public void Knowledge_base_loads_and_matches_wildcards()
    {
        var kb = KnowledgeBase.Default;
        Assert.True(kb.Bugchecks.Count > 30);
        Assert.Equal("wifi", kb.FindModule("Netwtw10.sys")!.Kind);
        Assert.Equal("wifi", kb.FindModule(@"C:\Windows\System32\drivers\netwtw14.sys")!.Kind);
        Assert.Equal("DRIVER_POWER_STATE_FAILURE", kb.FindBugcheck(0x9F)!.Name);
        Assert.Equal("0x9F", KnowledgeBase.NormalizeCode("0x0000009f"));
        Assert.True(kb.IsCoreModule("ntoskrnl.exe"));
        Assert.False(kb.IsCoreModule("nvlddmkm.sys"));
    }

    [Fact]
    public void Bsod_event_with_minidump_names_the_driver_in_portuguese()
    {
        var dumpBytes = DumpReaderTests.BuildTriageDump(0x9F, new ulong[] { 3, 0, 0, 0 },
            new[] { ("ntoskrnl.exe", 0xFFFFF80000000000UL, 0x1000000u), ("Netwtw10.sys", 0xFFFFF80005000000UL, 0x400000u) },
            new ulong[] { 0xFFFFF80005000100 });
        var dump = KernelDumpReader.Parse(dumpBytes, @"C:\Windows\Minidump\121426-12345-01.dmp", T.AddMinutes(-2));

        var bsod = Ev("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001, T,
            "0x0000009f (0x0000000000000003, 0xffffc10f, 0xffff, 0xffff)", @"C:\Windows\Minidump\121426-12345-01.dmp", "abc");
        var kp41 = Ev("System", "Microsoft-Windows-Kernel-Power", 41, T.AddMinutes(-1), "159", "3", "0", "0", "0", "false", "0");

        var list = D.Analyze(new[] { bsod, kp41 }, new[] { dump });

        var inc = Assert.Single(list); // Kernel-Power 41 do mesmo travamento não vira item separado
        Assert.Equal(IncidentCategory.TelaAzul, inc.Category);
        Assert.Equal("Netwtw10.sys", inc.Culprit);
        Assert.Contains("Wi-Fi Intel", inc.Title);
        Assert.Contains("suspensão", inc.Title);
        Assert.Contains(inc.Recommendations, r => r.Contains("Wi-Fi"));
    }

    [Fact]
    public void Kernel_power_41_without_bugcheck_is_sudden_shutdown()
    {
        var kp41 = Ev("System", "Microsoft-Windows-Kernel-Power", 41, T, "0", "0", "0", "0", "0", "false", "0");
        var shut = Ev("System", "EventLog", 6008, T.AddSeconds(5));
        var inc = Assert.Single(D.Analyze(new[] { kp41, shut }, Array.Empty<DumpAnalysis>()));
        Assert.Equal(IncidentCategory.DesligamentoInesperado, inc.Category);
        Assert.Contains("sem tela azul", inc.Title);
    }

    [Fact]
    public void App_crash_in_gpu_dll_blames_the_video_driver()
    {
        var e = Ev("Application", "Application Error", 1000, T,
            "game.exe", "1.0.0.0", "65000000", "nvwgf2umx.dll", "32.0.15.6094", "66000000", "c0000005", "0000000000123456", "1a2b", "01db", @"C:\Games\game.exe", @"C:\Windows\System32\DriverStore\nvwgf2umx.dll");
        var inc = D.FromEvent(e)!;
        Assert.Equal(IncidentCategory.TravamentoApp, inc.Category);
        Assert.Equal("nvwgf2umx.dll", inc.Culprit);
        Assert.Contains("game fechou sozinho", inc.Title);
        Assert.Contains("NVIDIA", inc.Title);
        Assert.Contains("0xC0000005", inc.Technical["Código da exceção"]);
    }

    [Fact]
    public void App_crash_in_ntdll_does_not_blame_windows()
    {
        var e = Ev("Application", "Application Error", 1000, T,
            "chrome.exe", "120", "0", "ntdll.dll", "10.0", "0", "c0000374", "00000000000f1234");
        var inc = D.FromEvent(e)!;
        Assert.StartsWith("Google Chrome fechou sozinho", inc.Title);
        Assert.Contains("não que o Windows esteja com defeito", inc.Explanation);
        Assert.Equal("chrome.exe", inc.Culprit);
    }

    [Fact]
    public void Display_4101_is_video_driver_reset()
    {
        var inc = D.FromEvent(Ev("System", "Display", 4101, T, "amdkmdag", ""))!;
        Assert.Equal(IncidentCategory.DriverVideo, inc.Category);
        Assert.Contains("AMD Radeon", inc.Title);
    }

    [Fact]
    public void Repeated_crashes_are_grouped()
    {
        var evs = Enumerable.Range(0, 4).Select(i => Ev("Application", "Application Error", 1000, T.AddHours(-i),
            "app.exe", "1", "0", "app.exe", "1", "0", "c0000005", "0"));
        var inc = Assert.Single(D.Analyze(evs, Array.Empty<DumpAnalysis>()));
        Assert.Equal(4, inc.Occurrences);
        Assert.Equal(T, inc.Timestamp);
    }

    [Fact]
    public void Unknown_events_only_when_requested_and_noise_filtered()
    {
        var x = Ev("System", "SomeVendorDriver", 5, T);
        var dcom = Ev("System", "Microsoft-Windows-DistributedCOM", 10016, T);
        Assert.Null(D.FromEvent(x));
        Assert.NotNull(D.FromEvent(x, includeUnknown: true));
        Assert.True(D.FromEvent(dcom)!.Benign); // ruído conhecido: explicado, mas escondido por padrão
    }

    [Theory]
    [InlineData(0, "agora mesmo")]
    [InlineData(5, "há 5 minutos")]
    [InlineData(120, "há 2 horas")]
    public void Relative_time_in_portuguese(int minutesAgo, string expected)
        => Assert.Equal(expected, TimeText.Relative(T.AddMinutes(-minutesAgo), T));
}

public class RealWorldFeedbackTests
{
    static readonly Diagnoser D = new();
    static readonly DateTime T = new(2026, 12, 14, 9, 0, 0);
    static RawEvent Ev(string log, string provider, int id, DateTime t, params string[] props) =>
        new() { LogName = log, Provider = provider, EventId = id, TimeCreated = t, Level = 2, Properties = props };

    [Fact]
    public void Service_7009_uses_service_name_not_timeout_and_groups_with_7000()
    {
        var a = Ev("System", "Service Control Manager", 7009, T, "90000", "Steam Client Service");
        var b = Ev("System", "Service Control Manager", 7000, T.AddSeconds(1), "Steam Client Service", "%%1053");
        var inc = Assert.Single(D.Analyze(new[] { a, b }, Array.Empty<DumpAnalysis>()));
        Assert.Contains("Steam Client Service", inc.Title);
        Assert.Equal(2, inc.Occurrences);
    }

    [Fact]
    public void Harmless_windows_service_and_noise_are_hidden_but_counted()
    {
        var evs = new[]
        {
            Ev("System", "Service Control Manager", 7023, T, "Gerenciador de Mapas Baixados", "%%50"),
            Ev("System", "Microsoft-Windows-DistributedCOM", 10016, T),
            Ev("System", "Microsoft-Windows-Windows Firewall With Advanced Security", 2042, T),
            Ev("Application", "VSS", 8193, T, "CoCreateInstance", "0x8007045b"),
        };
        Assert.Empty(D.Analyze(evs, Array.Empty<DumpAnalysis>()));
        Assert.Equal(4, D.LastIgnored.Values.Sum());
        var all = D.Analyze(evs, Array.Empty<DumpAnalysis>(), includeUnknown: true);
        Assert.Equal(4, all.Count);
        Assert.Contains(all, i => i.Recommendations.Any(r => r.Contains("Manual")));
    }

    [Fact]
    public void Python_ctypes_crash_points_to_script_without_overlay_advice()
    {
        var e = Ev("Application", "Application Error", 1000, T,
            "pythonw.exe", "3.12.10150.1013", "0", "_ctypes.pyd", "3.12", "0", "c0000005", "79b7");
        var inc = D.FromEvent(e)!;
        Assert.Contains("ctypes", inc.Explanation);
        Assert.DoesNotContain(inc.Recommendations, r => r.Contains("overlay", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(inc.Recommendations, r => r.Contains("script"));
    }

    [Fact]
    public void Single_storage_reset_is_low_and_repeated_gets_higher()
    {
        var one = Assert.Single(D.Analyze(new[] { Ev("System", "storahci", 129, T, @"\Device\RaidPort0") }, Array.Empty<DumpAnalysis>()));
        Assert.Equal(Severity.Baixa, one.Severity);
        var many = Assert.Single(D.Analyze(Enumerable.Range(0, 3).Select(i => Ev("System", "storahci", 129, T.AddHours(i), @"\Device\RaidPort0")), Array.Empty<DumpAnalysis>()));
        Assert.Equal(Severity.Media, many.Severity);
    }

    [Fact]
    public void Windows_update_in_use_error_is_explained()
    {
        var inc = D.FromEvent(Ev("System", "Microsoft-Windows-WindowsUpdateClient", 20, T, "0x80073d02", "9NTXGKQ8P7N0-MicrosoftWindows.CrossDevice", "{guid}"), includeUnknown: true)!;
        Assert.Contains("0x80073D02", inc.Title);
        Assert.Contains("em uso", inc.Explanation);
    }

    [Fact]
    public void Shutdown_7024_and_titles_without_nested_parentheses()
    {
        var e = Ev("System", "Service Control Manager", 7024, T, "Serviço de Transferência Inteligente em Segundo Plano", "%%1115");
        Assert.True(D.FromEvent(e)!.Benign);
        var py = D.FromEvent(Ev("Application", "Application Error", 1000, T, "python.exe", "3.15", "0", "_ctypes.pyd", "3.15", "0", "c0000005", "24b1"))!;
        Assert.DoesNotContain("))", py.Title);
        Assert.Equal("Média", py.SeverityLabel);
    }

    [Fact]
    public void LiveDump_1B0_blames_amd_driver_and_hides_hash_build_date()
    {
        var bytes = DumpReaderTests.BuildTriageDump(0x1B0, new ulong[] { 2, 0xFFFFFFFFC0000001, 0x108, 0xFFFFF80000001000 },
            new[] { ("ntoskrnl.exe", 0xFFFFF80000000000UL, 0x1000000u), ("amdkmdag.sys", 0xFFFFF80006000000UL, 0x4000000u) },
            Array.Empty<ulong>());
        var dump = DiagnosticoWin.Core.Dumps.KernelDumpReader.Parse(bytes, @"C:\WINDOWS\LiveKernelReports\WATCHDOG\WATCHDOG-20261214-1020.dmp", T);
        var inc = D.FromDump(dump, isLive: true);
        Assert.Equal(IncidentCategory.DriverVideo, inc.Category);
        Assert.Contains("falhou ao iniciar", inc.Title);
        Assert.Contains("AMD Radeon", inc.Title);
        Assert.Contains("INICIAR", inc.Technical["Leitura dos parâmetros"]);
        Assert.Null(new LoadedDriver("x.sys", 0, 0x1000, 0xB8000000).BuildDate); // 2067: hash, não data
    }
}
