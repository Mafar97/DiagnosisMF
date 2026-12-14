namespace DiagnosticoWin.Core.Models;

/// <summary>Evento bruto do Log de Eventos, independente da API do Windows (facilita testes).</summary>
public sealed class RawEvent
{
    public required string LogName { get; init; }
    public required string Provider { get; init; }
    public required int EventId { get; init; }
    public required DateTime TimeCreated { get; init; }
    public int Level { get; init; }
    public long? RecordId { get; init; }
    public IReadOnlyList<string> Properties { get; init; } = Array.Empty<string>();
    public string? Message { get; init; }

    public string Prop(int i) => i < Properties.Count ? Properties[i] ?? "" : "";
}
