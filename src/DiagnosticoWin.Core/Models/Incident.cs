namespace DiagnosticoWin.Core.Models;

public enum IncidentCategory
{
    TelaAzul,
    DesligamentoInesperado,
    TravamentoApp,
    AppCongelou,
    DriverVideo,
    DriverFalhou,
    Hardware,
    Disco,
    Servico,
    Memoria,
    Temperatura,
    Outro
}

public enum Severity
{
    Baixa = 0,
    Media = 1,
    Alta = 2,
    Critica = 3
}

/// <summary>Um problema já "traduzido" para linguagem simples.</summary>
public sealed class Incident
{
    public required DateTime Timestamp { get; init; }
    public required IncidentCategory Category { get; init; }
    public required Severity Severity { get; set; }

    /// <summary>Frase curta: "Tela azul causada pelo driver de vídeo NVIDIA".</summary>
    public required string Title { get; init; }

    /// <summary>O que aconteceu, em linguagem simples.</summary>
    public required string Explanation { get; init; }

    /// <summary>Passos práticos, do mais provável ao menos provável.</summary>
    public List<string> Recommendations { get; init; } = new();

    /// <summary>Componente suspeito (driver, programa, DLL), se identificado.</summary>
    public string? Culprit { get; set; }

    /// <summary>Quão confiável é a identificação do culpado.</summary>
    public string? Confidence { get; set; }

    /// <summary>Dados técnicos originais (código, IDs, caminhos de arquivo).</summary>
    public Dictionary<string, string> Technical { get; init; } = new();

    /// <summary>Fonte: "Log System / Kernel-Power 41", "Minidump", ...</summary>
    public required string Source { get; init; }

    /// <summary>Quantas vezes o mesmo problema se repetiu (após agrupamento).</summary>
    public int Occurrences { get; set; } = 1;

    /// <summary>Conhecido como inofensivo: só aparece quando o usuário pede para ver tudo.</summary>
    public bool Benign { get; set; }

    public string CategoryLabel => Category switch
    {
        IncidentCategory.TelaAzul => "Tela azul (BSOD)",
        IncidentCategory.DesligamentoInesperado => "Desligamento inesperado",
        IncidentCategory.TravamentoApp => "Programa fechou sozinho",
        IncidentCategory.AppCongelou => "Programa parou de responder",
        IncidentCategory.DriverVideo => "Driver de vídeo reiniciado",
        IncidentCategory.DriverFalhou => "Driver não carregou",
        IncidentCategory.Hardware => "Erro de hardware",
        IncidentCategory.Disco => "Problema no disco",
        IncidentCategory.Servico => "Serviço do Windows falhou",
        IncidentCategory.Memoria => "Pouca memória",
        IncidentCategory.Temperatura => "Processador limitado",
        _ => "Outro erro"
    };

    public string SeverityLabel => Severity switch
    {
        Severity.Critica => "Grave",
        Severity.Alta => "Alta",
        Severity.Media => "Média",
        _ => "Baixa"
    };

    public string TechnicalText =>
        string.Join(Environment.NewLine, Technical.Select(kv => $"{kv.Key}: {kv.Value}"));
}
