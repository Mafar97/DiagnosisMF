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
        $"{Ignored.Values.Sum()} eventos informativos não viraram item (mais comuns: " +
        string.Join(", ", Ignored.OrderByDescending(kv => kv.Value).Take(4).Select(kv => $"{kv.Key.Replace("Microsoft-Windows-", "")} ×{kv.Value}")) + ").";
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
        sb.AppendLine($"# Relatório do Diagnosis MF");
        sb.AppendLine($"Gerado em {r.ScannedAt:dd/MM/yyyy HH:mm} · período: {periodLabel} · {r.EventsRead} eventos e {r.DumpsRead} dumps analisados");
        if (r.IgnoredSummary != null) sb.AppendLine(r.IgnoredSummary + (r.ShowsAll ? "" : " Use --todos para ver os avisos inofensivos."));
        sb.AppendLine();
        foreach (var g in r.Incidents.GroupBy(i => i.CategoryLabel).OrderByDescending(g => g.Max(i => i.Severity)))
        {
            int items = g.Count(), occ = g.Sum(i => i.Occurrences);
            sb.AppendLine($"- **{g.Key}**: {items} {(items == 1 ? "problema" : "problemas")}" + (occ > items ? $" ({occ} ocorrências)" : ""));
        }
        sb.AppendLine();
        foreach (var i in r.Incidents)
        {
            sb.AppendLine($"## {i.Title}");
            sb.AppendLine($"*{i.CategoryLabel} · gravidade {i.SeverityLabel} · {TimeText.Relative(i.Timestamp, r.ScannedAt)} ({i.Timestamp:dd/MM/yyyy HH:mm})" +
                          (i.Occurrences > 1 ? $" · repetiu {i.Occurrences} vezes" : "") + "*");
            sb.AppendLine();
            sb.AppendLine(i.Explanation);
            if (i.Recommendations.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("**Como resolver:**");
                int n = 1;
                foreach (var rec in i.Recommendations) sb.AppendLine($"{n++}. {rec}");
            }
            sb.AppendLine();
            sb.AppendLine("<details><summary>Detalhes técnicos</summary>");
            sb.AppendLine();
            sb.AppendLine("```");
            sb.AppendLine(i.TechnicalText);
            sb.AppendLine("```");
            sb.AppendLine("</details>");
            sb.AppendLine();
        }
        if (r.Warnings.Count > 0)
        {
            sb.AppendLine("## Avisos da análise");
            foreach (var w in r.Warnings) sb.AppendLine($"- {w}");
        }
        return sb.ToString();
    }
}
