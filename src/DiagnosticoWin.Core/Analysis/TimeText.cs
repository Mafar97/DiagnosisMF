using DiagnosticoWin.Core.Localization;
using System.Globalization;

namespace DiagnosticoWin.Core.Analysis;

public static class TimeText
{


    /// <summary>"agora mesmo", "há 5 minutos", "há 2 horas", "ontem às 14:30", "há 3 dias", "12/03/2026 14:30".</summary>
    public static string Relative(DateTime when, DateTime now)
    {
        var diff = now - when;
        if (diff.TotalSeconds < 0) return when.ToString(L.DateTimeFormat);
        if (diff.TotalMinutes < 1) return L.T("agora mesmo");
        if (diff.TotalMinutes < 60) { int m = (int)diff.TotalMinutes; return m == 1 ? L.T("há 1 minuto") : L.T("há {0} minutos", m); }
        if (diff.TotalHours < 24 && when.Date == now.Date) { int h = (int)diff.TotalHours; return h == 1 ? L.T("há 1 hora") : L.T("há {0} horas", h); }
        if (when.Date == now.Date.AddDays(-1)) return L.T("ontem às {0}", when.ToString("HH:mm"));
        if (diff.TotalDays < 7) return L.T("há {0} dias, às {1}", (int)Math.Ceiling((now.Date - when.Date).TotalDays), when.ToString("HH:mm"));
        return when.ToString(L.DateTimeFormat);
    }
}
