using System.Text.RegularExpressions;
using DiagnosticoWin.Core.Analysis;
using DiagnosticoWin.Core.Dumps;
using DiagnosticoWin.Core.Localization;
using DiagnosticoWin.Core.Models;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DiagnosticoWin.Tests;

public class LocalizationTests
{
    static readonly Regex Placeholder = new(@"\{\d+(?::[^}]*)?\}");

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("ja")]
    [InlineData("tl")]
    [InlineData("zh-Hans")]
    public void Catalog_is_complete_and_keeps_placeholders(string code)
    {
        var cat = L.LoadCatalog(code);
        Assert.True(cat.Count > 600, $"{code}: só {cat.Count} traduções");
        foreach (var (pt, tr) in cat)
        {
            var a = Placeholder.Matches(pt).Select(m => m.Value).Order();
            var b = Placeholder.Matches(tr).Select(m => m.Value).Order();
            Assert.True(a.SequenceEqual(b), $"{code}: marcadores diferentes em \"{pt}\" → \"{tr}\"");
            Assert.False(string.IsNullOrWhiteSpace(tr), $"{code}: tradução vazia para \"{pt}\"");
        }
    }

    [Fact]
    public void Default_language_is_portuguese_and_unknown_codes_fall_back()
    {
        Assert.Equal("pt-BR", L.Language);
        try
        {
            L.Language = "xx";
            Assert.Equal("pt-BR", L.Language);
            Assert.Equal("Telas azuis", L.T("Telas azuis"));
        }
        finally { L.Language = "pt-BR"; }
    }

    [Fact]
    public void Blue_screen_diagnosis_comes_out_in_the_chosen_language()
    {
        var dumpBytes = DumpReaderTests.BuildTriageDump(0x9F, new ulong[] { 3, 0, 0, 0 },
            new[] { ("ntoskrnl.exe", 0xFFFFF80000000000UL, 0x1000000u), ("Netwtw10.sys", 0xFFFFF80005000000UL, 0x400000u) },
            new ulong[] { 0xFFFFF80005000100 });
        var t = new DateTime(2026, 12, 14, 9, 0, 0);
        var ev = new RawEvent { LogName = "System", Provider = "Microsoft-Windows-WER-SystemErrorReporting", EventId = 1001, TimeCreated = t, Level = 2,
            Properties = new[] { "0x0000009f (0x0000000000000003, 0xffffc10f, 0xffff, 0xffff)", @"C:\Windows\Minidump\a.dmp", "abc" } };
        try
        {
            foreach (var (code, word) in new[] { ("en", "Blue screen"), ("es", "Pantalla azul"), ("ja", "ブルースクリーン"), ("tl", "Blue screen"), ("zh-Hans", "蓝屏") })
            {
                L.Language = code;
                var dump = KernelDumpReader.Parse(dumpBytes, @"C:\Windows\Minidump\a.dmp", t.AddMinutes(-2));
                var inc = Assert.Single(new Diagnoser().Analyze(new[] { ev }, new[] { dump }));
                Assert.Contains(word, inc.Title);
                Assert.DoesNotContain("Atualize", string.Join(" ", inc.Recommendations));
                Assert.DoesNotContain("Tela azul", inc.CategoryLabel);
            }
        }
        finally { L.Language = "pt-BR"; }
    }
}
