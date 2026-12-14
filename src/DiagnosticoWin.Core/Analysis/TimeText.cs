using System.Globalization;

namespace DiagnosticoWin.Core.Analysis;

public static class TimeText
{
    static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>"agora mesmo", "há 5 minutos", "há 2 horas", "ontem às 14:30", "há 3 dias", "12/03/2026 14:30".</summary>
    public static string Relative(DateTime when, DateTime now)
    {
        var diff = now - when;
        if (diff.TotalSeconds < 0) return when.ToString("dd/MM/yyyy HH:mm", PtBr);
        if (diff.TotalMinutes < 1) return "agora mesmo";
        if (diff.TotalMinutes < 60) { int m = (int)diff.TotalMinutes; return m == 1 ? "há 1 minuto" : $"há {m} minutos"; }
        if (diff.TotalHours < 24 && when.Date == now.Date) { int h = (int)diff.TotalHours; return h == 1 ? "há 1 hora" : $"há {h} horas"; }
        if (when.Date == now.Date.AddDays(-1)) return $"ontem às {when:HH:mm}";
        if (diff.TotalDays < 7) return $"há {(int)Math.Ceiling((now.Date - when.Date).TotalDays)} dias, às {when:HH:mm}";
        return when.ToString("dd/MM/yyyy 'às' HH:mm", PtBr);
    }
}
