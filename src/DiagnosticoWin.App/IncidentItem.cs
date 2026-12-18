using DiagnosticoWin.Core.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using DiagnosticoWin.Core.Analysis;
using DiagnosticoWin.Core.Models;

namespace DiagnosticoWin.App;

/// <summary>Incidente preparado para exibição.</summary>
public sealed class IncidentItem
{
    public Incident Model { get; }
    public IncidentItem(Incident m) => Model = m;

    public string Title => Model.Title;
    public string Explanation => Model.Explanation;
    public string Header => $"{Icon}  {Model.CategoryLabel}  ·  {TimeText.Relative(Model.Timestamp, DateTime.Now)}  ·  {Model.Timestamp.ToString(L.DateTimeFormat)}";
    public string? OccurrencesText => Model.Occurrences > 1 ? L.T("repetiu {0}×", Model.Occurrences) : null;
    public bool HasOccurrences => Model.Occurrences > 1;
    public IEnumerable<string> Steps => Model.Recommendations.Select((r, i) => $"{i + 1}.  {r}");
    public bool HasSteps => Model.Recommendations.Count > 0;
    public string Technical => L.T("Fonte: {0}", Model.Source) + Environment.NewLine + Model.TechnicalText;
    public string? CulpritText => Model.Culprit == null ? null :
        L.T("Suspeito: {0}", Model.Culprit) + (Model.Confidence != null ? L.T("  (confiança {0})", Model.Confidence) : "");
    public bool HasCulprit => Model.Culprit != null;

    public string Icon => Model.Category switch
    {
        IncidentCategory.TelaAzul => "🟦",
        IncidentCategory.DesligamentoInesperado => "⚡",
        IncidentCategory.TravamentoApp => "💥",
        IncidentCategory.AppCongelou => "⏳",
        IncidentCategory.DriverVideo => "🖥",
        IncidentCategory.DriverFalhou => "🧩",
        IncidentCategory.Hardware => "🔧",
        IncidentCategory.Disco => "💽",
        IncidentCategory.Servico => "⚙",
        IncidentCategory.Memoria => "📉",
        IncidentCategory.Temperatura => "🌡",
        _ => "•"
    };

    public Brush SeverityBrush => Model.Severity switch
    {
        Severity.Critica => B("#DC2626"),
        Severity.Alta => B("#EA580C"),
        Severity.Media => B("#D97706"),
        _ => B("#64748B")
    };

    public string SeverityText => Model.Severity switch
    {
        Severity.Critica => L.T("Grave"),
        Severity.Alta => L.T("Alta"),
        Severity.Media => L.T("Média"),
        _ => L.T("Baixa")
    };

    static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
