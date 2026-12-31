using DiagnosticoWin.Core.Localization;
using System.Runtime.Versioning;
using System.Text;
using DiagnosticoWin.Core.Collectors;
using DiagnosticoWin.Core.Dumps;
using DiagnosticoWin.Core.Models;
using DiagnosticoWin.Core.Rules;

namespace DiagnosticoWin.Core.Analysis;

public sealed class ScanResult
{
    public List<Incident> Incidents { get; init; } = new();
    public List<string> Warnings { get; init; } = new();
    public int EventsRead { get; init; }
    public int DumpsRead { get; init; }
    public bool ShowsAll { get; init; }
    public IReadOnlyDictionary<string, int> Ignored { get; init; } = new Dictionary<string, int>();
    public string? IgnoredSummary => Ignored.Count == 0 ? null :
        L.T("{0} eventos informativos não viraram item (mais comuns: {1}).", Ignored.Values.Sum(),
        string.Join(", ", Ignored.OrderByDescending(kv => kv.Value).Take(4).Select(kv => $"{kv.Key.Replace("Microsoft-Windows-", "")} ×{kv.Value}")));
    public DateTime ScannedAt { get; init; } = DateTime.Now;
}

/// <summary>Ponto de entrada usado pela interface e pela linha de comando.</summary>
public sealed class DiagnosticService
{
    public KnowledgeBase Kb { get; }
    public Diagnoser Diagnoser { get; }

    public DiagnosticService(KnowledgeBase? kb = null)
    {
        Kb = kb ?? KnowledgeBase.Default;
        Diagnoser = new Diagnoser(Kb);
    }

    [SupportedOSPlatform("windows")]
    public ScanResult Scan(TimeSpan period, bool includeUnknown = false)
    {
        var warnings = new List<string>();
        var events = EventLogCollector.Collect(period, warnings);
        var dumps = DumpCollector.Collect(DateTime.Now - period, Kb, warnings);
        var incidents = Diagnoser.Analyze(events, dumps, includeUnknown);
        return new ScanResult { ShowsAll = includeUnknown, Incidents = incidents, Warnings = warnings.Distinct().ToList(), EventsRead = events.Count, DumpsRead = dumps.Count,
                                Ignored = new Dictionary<string, int>(Diagnoser.LastIgnored) };
    }

    public static string ToMarkdown(ScanResult r, string periodLabel)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L.T("# Relatório do Diagnosis MFR"));
        sb.AppendLine(L.T("Gerado em {0} · período: {1} · {2} eventos e {3} dumps analisados", r.ScannedAt.ToString(L.DateTimeFormat), periodLabel, r.EventsRead, r.DumpsRead));
        if (r.IgnoredSummary != null) sb.AppendLine(r.IgnoredSummary + (r.ShowsAll ? "" : L.T(" Use --todos para ver os avisos inofensivos.")));
        sb.AppendLine();
        foreach (var g in r.Incidents.GroupBy(i => i.CategoryLabel).OrderByDescending(g => g.Max(i => i.Severity)))
        {
            int items = g.Count(), occ = g.Sum(i => i.Occurrences);
            sb.AppendLine($"- **{g.Key}**: " + (items == 1 ? L.T("1 problema") : L.T("{0} problemas", items)) + (occ > items ? L.T(" ({0} ocorrências)", occ) : ""));
        }
        sb.AppendLine();
        foreach (var i in r.Incidents)
        {
            sb.AppendLine($"## {i.Title}");
            sb.AppendLine("*" + L.T("{0} · gravidade {1} · {2} ({3})", i.CategoryLabel, i.SeverityLabel, TimeText.Relative(i.Timestamp, r.ScannedAt), i.Timestamp.ToString(L.DateTimeFormat)) +
                          (i.Occurrences > 1 ? L.T(" · repetiu {0} vezes", i.Occurrences) : "") + "*");
            sb.AppendLine();
            sb.AppendLine(i.Explanation);
            if (i.Recommendations.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(L.T("**Como resolver:**"));
                int n = 1;
                foreach (var rec in i.Recommendations) sb.AppendLine($"{n++}. {rec}");
            }
            sb.AppendLine();
            sb.AppendLine(L.T("<details><summary>Detalhes técnicos</summary>"));
            sb.AppendLine();
            sb.AppendLine("```");
            sb.AppendLine(i.TechnicalText);
            sb.AppendLine("```");
            sb.AppendLine("</details>");
            sb.AppendLine();
        }
        if (r.Warnings.Count > 0)
        {
            sb.AppendLine(L.T("## Avisos da análise"));
            foreach (var w in r.Warnings) sb.AppendLine($"- {w}");
        }
        return sb.ToString();
    }
}
