using DiagnosticoWin.Core.Localization;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using DiagnosticoWin.Core.Models;

namespace DiagnosticoWin.Core.Collectors;

/// <summary>Lê os logs System e Application (críticos, erros e avisos) do período pedido.</summary>
[SupportedOSPlatform("windows")]
public static class EventLogCollector
{
    public static readonly string[] Logs = { "System", "Application" };
    const string LevelFilter = "(Level=1 or Level=2 or Level=3)";

    public static List<RawEvent> Collect(TimeSpan period, List<string> warnings, int maxPerLog = 5000)
    {
        var result = new List<RawEvent>();
        long ms = (long)period.TotalMilliseconds;
        foreach (var log in Logs)
        {
            var query = new EventLogQuery(log, PathType.LogName,
                $"*[System[{LevelFilter} and TimeCreated[timediff(@SystemTime) <= {ms}]]]")
            { ReverseDirection = true };
            try
            {
                using var reader = new EventLogReader(query);
                int n = 0;
                for (EventRecord? r = reader.ReadEvent(); r != null && n < maxPerLog; r = reader.ReadEvent(), n++)
                    using (r) { if (Convert(r, log) is { } e) result.Add(e); }
            }
            catch (UnauthorizedAccessException) { warnings.Add(L.T("Sem permissão para ler o log {0}.", log)); }
            catch (EventLogException ex) { warnings.Add(L.T("Erro ao ler o log {0}: {1}", log, ex.Message)); }
        }
        return result;
    }

    public static RawEvent? Convert(EventRecord r, string logName)
    {
        try
        {
            var props = new List<string>();
            foreach (var p in r.Properties)
                props.Add(p.Value switch
                {
                    null => "",
                    byte[] b => BitConverter.ToString(b),
                    var v => v.ToString() ?? ""
                });
            string? msg = null;
            try { msg = r.FormatDescription(); } catch { /* provedor sem mensagem registrada */ }
            return new RawEvent
            {
                LogName = logName,
                Provider = r.ProviderName ?? "",
                EventId = r.Id,
                Level = r.Level ?? 0,
                TimeCreated = r.TimeCreated ?? DateTime.Now,
                RecordId = r.RecordId,
                Properties = props,
                Message = msg
            };
        }
        catch { return null; }
    }
}

/// <summary>Observa os logs em tempo real e avisa quando chega um evento novo.</summary>
[SupportedOSPlatform("windows")]
public sealed class EventMonitor : IDisposable
{
    readonly List<EventLogWatcher> watchers = new();
    public event Action<RawEvent>? EventArrived;

    public void Start()
    {
        foreach (var log in EventLogCollector.Logs)
        {
            var q = new EventLogQuery(log, PathType.LogName, "*[System[(Level=1 or Level=2 or Level=3)]]");
            var w = new EventLogWatcher(q);
            w.EventRecordWritten += (_, a) =>
            {
                if (a.EventRecord == null) return;
                using var rec = a.EventRecord;
                if (EventLogCollector.Convert(rec, log) is { } e) EventArrived?.Invoke(e);
            };
            w.Enabled = true;
            watchers.Add(w);
        }
    }

    public void Dispose()
    {
        foreach (var w in watchers) { w.Enabled = false; w.Dispose(); }
        watchers.Clear();
    }
}
