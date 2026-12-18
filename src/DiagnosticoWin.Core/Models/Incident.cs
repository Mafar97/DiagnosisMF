using DiagnosticoWin.Core.Localization;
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
        IncidentCategory.TelaAzul => L.T("Tela azul (BSOD)"),
        IncidentCategory.DesligamentoInesperado => L.T("Desligamento inesperado"),
        IncidentCategory.TravamentoApp => L.T("Programa fechou sozinho"),
        IncidentCategory.AppCongelou => L.T("Programa parou de responder"),
        IncidentCategory.DriverVideo => L.T("Driver de vídeo reiniciado"),
        IncidentCategory.DriverFalhou => L.T("Driver não carregou"),
        IncidentCategory.Hardware => L.T("Erro de hardware"),
        IncidentCategory.Disco => L.T("Problema no disco"),
        IncidentCategory.Servico => L.T("Serviço do Windows falhou"),
        IncidentCategory.Memoria => L.T("Pouca memória"),
        IncidentCategory.Temperatura => L.T("Processador limitado"),
        _ => L.T("Outro erro")
    };

    public string SeverityLabel => Severity switch
    {
        Severity.Critica => L.T("Grave"),
        Severity.Alta => L.T("Alta"),
        Severity.Media => L.T("Média"),
        _ => L.T("Baixa")
    };

    public string TechnicalText =>
        string.Join(Environment.NewLine, Technical.Select(kv => $"{kv.Key}: {kv.Value}"));
}
