using System.Globalization;
using System.Text.RegularExpressions;
using DiagnosticoWin.Core.Models;
using DiagnosticoWin.Core.Rules;
using DiagnosticoWin.Core.Localization;

namespace DiagnosticoWin.Core.Analysis;

/// <summary>Transforma eventos brutos e dumps em diagnósticos legíveis em português.</summary>
public sealed class Diagnoser
{
    readonly KnowledgeBase kb;
    public Diagnoser(KnowledgeBase? kb = null) => this.kb = kb ?? KnowledgeBase.Default;

    /// <summary>Eventos da última análise que não viraram item (inofensivos ou não classificados), por "Provedor ID".</summary>
    public IReadOnlyDictionary<string, int> LastIgnored { get; private set; } = new Dictionary<string, int>();

    public static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(20);

    /// <summary>Análise completa: gera os incidentes, une duplicados (ex.: tela azul + Kernel-Power 41) e agrupa repetições.</summary>
    public List<Incident> Analyze(IEnumerable<RawEvent> events, IEnumerable<DumpAnalysis> dumps, bool includeUnknown = false, bool group = true)
    {
        var dumpList = dumps.ToList();
        var evs = events.OrderBy(e => e.TimeCreated).ToList();
        var incidents = new List<Incident>();
        var usedDumps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ignored = new Dictionary<string, int>();
        LastIgnored = ignored;

        // 1) Telas azuis registradas pelo Windows (com ligação ao arquivo de dump).
        foreach (var e in evs.Where(IsBugCheckEvent))
        {
            var dump = MatchDump(e, dumpList);
            if (dump != null) usedDumps.Add(dump.FilePath);
            incidents.Add(FromBugCheckEvent(e, dump));
        }

        // 2) Dumps sem evento correspondente (log limpo, ou relatórios de travamento recuperado).
        foreach (var d in dumpList.Where(d => !usedDumps.Contains(d.FilePath) && d.Error == null))
        {
            bool isLive = d.FilePath.Contains("LiveKernelReports", StringComparison.OrdinalIgnoreCase);
            if (!isLive && incidents.Any(i => i.Category == IncidentCategory.TelaAzul && Near(i.Timestamp, d.FileTime, CrashWindow)))
                continue;
            incidents.Add(FromDump(d, isLive));
        }

        // 3) Restante dos eventos.
        foreach (var e in evs.Where(e => !IsBugCheckEvent(e)))
        {
            if (IsKernelPower41(e) || IsUnexpectedShutdown(e))
            {
                // O Kernel-Power 41 / EventLog 6008 aparecem no boot seguinte a uma tela azul: não duplicar.
                if (incidents.Any(i => i.Category is IncidentCategory.TelaAzul or IncidentCategory.DesligamentoInesperado
                                       && Near(i.Timestamp, e.TimeCreated, CrashWindow)))
                    continue;
            }
            var inc = FromEvent(e, includeUnknown);
            if (inc == null || (inc.Benign && !includeUnknown))
            {
                var key = $"{e.Provider} {e.EventId}";
                ignored[key] = ignored.GetValueOrDefault(key) + 1;
                continue;
            }
            incidents.Add(inc);
        }

        var ordered = incidents.OrderByDescending(i => i.Timestamp).ToList();
        return group ? Group(ordered) : ordered;
    }

    static bool Near(DateTime a, DateTime b, TimeSpan w) => (a - b).Duration() <= w;

    static bool IsBugCheckEvent(RawEvent e) =>
        e.EventId == 1001 && e.Provider.Equals("Microsoft-Windows-WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase);
    static bool IsKernelPower41(RawEvent e) =>
        e.EventId == 41 && e.Provider.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase);
    static bool IsUnexpectedShutdown(RawEvent e) =>
        e.EventId == 6008 && e.Provider.Equals("EventLog", StringComparison.OrdinalIgnoreCase);

    /// <summary>Agrupa problemas idênticos: mostra o mais recente e quantas vezes ocorreu.</summary>
    public static List<Incident> Group(List<Incident> newestFirst)
    {
        var result = new List<Incident>();
        foreach (var g in newestFirst.GroupBy(i => (i.Category, i.Title, i.Culprit)))
        {
            var first = g.First();
            first.Occurrences = g.Count();
            // Problemas de disco/hardware que se repetem merecem mais atenção.
            if (first.Occurrences >= 3 && first.Category is IncidentCategory.Disco or IncidentCategory.Hardware && first.Severity < Severity.Alta)
                first.Severity++;
            if (first.Occurrences > 1)
                first.Technical[L.T("Ocorrências")] = string.Join(", ", g.Take(15).Select(i => i.Timestamp.ToString("dd/MM HH:mm"))) + (first.Occurrences > 15 ? " ..." : "");
            result.Add(first);
        }
        return result.OrderByDescending(i => i.Timestamp).ToList();
    }

    // ------------------------------------------------------------------ Telas azuis

    static readonly Regex BugCheckRx = new(@"0x([0-9a-fA-F]{1,8})\s*\((0x[0-9a-fA-F]+),\s*(0x[0-9a-fA-F]+),\s*(0x[0-9a-fA-F]+),\s*(0x[0-9a-fA-F]+)\)", RegexOptions.Compiled);

    DumpAnalysis? MatchDump(RawEvent e, List<DumpAnalysis> dumps)
    {
        var all = string.Join(" ", e.Properties) + " " + e.Message;
        var byName = dumps.FirstOrDefault(d => all.Contains(Path.GetFileName(d.FilePath), StringComparison.OrdinalIgnoreCase));
        if (byName != null) return byName;
        return dumps.Where(d => !d.FilePath.Contains("LiveKernelReports", StringComparison.OrdinalIgnoreCase)
                                && Near(d.FileTime, e.TimeCreated, CrashWindow))
                    .OrderBy(d => (d.FileTime - e.TimeCreated).Duration()).FirstOrDefault();
    }

    Incident FromBugCheckEvent(RawEvent e, DumpAnalysis? dump)
    {
        uint code = dump?.BugCheckCode ?? 0;
        ulong[]? prms = dump?.Parameters;
        var m = BugCheckRx.Match(string.Join(" ", e.Properties) + " " + e.Message);
        if (code == 0 && m.Success)
        {
            code = Convert.ToUInt32(m.Groups[1].Value, 16);
            prms = new[] { ParseHex(m.Groups[2].Value), ParseHex(m.Groups[3].Value), ParseHex(m.Groups[4].Value), ParseHex(m.Groups[5].Value) };
        }
        var inc = BuildBugCheck(e.TimeCreated, code, prms, dump, isLive: false, source: L.T("Log System: BugCheck (evento 1001)"));
        inc.Technical[L.T("Evento")] = $"{e.Provider} {e.EventId}";
        if (!string.IsNullOrWhiteSpace(e.Message)) inc.Technical[L.T("Mensagem original")] = e.Message!;
        return inc;
    }

    public Incident FromDump(DumpAnalysis d, bool isLive)
        => BuildBugCheck(d.FileTime, d.BugCheckCode, d.Parameters, d, isLive, isLive ? L.T("LiveKernelReports (travamento recuperado)") : "Minidump");

    Incident BuildBugCheck(DateTime when, uint code, ulong[]? prms, DumpAnalysis? dump, bool isLive, string source)
    {
        var info = kb.FindBugcheck(code);
        string codeName = info?.Name ?? (code == 0 ? L.T("desconhecido") : $"0x{code:X}");
        string? suspect = dump?.SuspectDriver;

        string title;
        if (isLive)
            title = L.T("Travamento recuperado sem tela azul: {0}", info != null ? L.T(info.Title) : codeName);
        else
            title = L.T("Tela azul: {0}", info != null ? L.T(info.Title) : L.T("erro {0}", codeName));
        if (suspect != null)
            title += L.T(" — provável causa: {0}", kb.Describe(suspect));

        var expl = info != null ? L.T(info.Explanation) : (L.T("O Windows parou com um erro grave do kernel. Este código ainda não está na base de regras; procure pelo nome técnico abaixo."));
        if (suspect != null)
            expl += L.T(" O driver suspeito é {0}, porque {1}.", kb.Describe(suspect), L.T(dump!.SuspectReason ?? ""));
        else if (dump == null && !isLive)
            expl += L.T(" Não foi encontrado o arquivo de minidump desta tela azul (abra o app como administrador ou verifique se o Windows está configurado para gravar 'Despejo de memória pequeno').");

        var recs = new List<string>();
        if (suspect != null && !kb.IsCoreModule(suspect)) recs.AddRange(kb.RecommendationsFor(suspect));
        if (info != null) recs.AddRange(info.Recommendations.Select(L.T));
        if (suspect != null && kb.IsCoreModule(suspect)) recs.AddRange(kb.RecommendationsFor(suspect));
        if (recs.Count == 0) recs.Add(L.T("Atualize os drivers de vídeo, rede e chipset e instale as atualizações do Windows."));

        var inc = new Incident
        {
            Timestamp = when,
            Category = isLive ? (IsVideo(code) ? IncidentCategory.DriverVideo : IncidentCategory.Hardware) : IncidentCategory.TelaAzul,
            Severity = isLive ? Severity.Media : Severity.Critica,
            Title = title,
            Explanation = expl,
            Recommendations = Dedup(recs),
            Culprit = suspect,
            Confidence = suspect == null ? null : (kb.IsCoreModule(suspect) ? "baixa" : "média/alta"),
            Source = source
        };
        inc.Technical[L.T("Código")] = $"0x{code:X8} ({codeName})";
        if (code == 0x1B0 && prms != null)
            inc.Technical[L.T("Leitura dos parâmetros")] = (prms[0] switch { 1 => L.T("falhou ao ADICIONAR o dispositivo de vídeo"), 2 => L.T("falhou ao INICIAR o dispositivo de vídeo"), _ => L.T("motivo {0}", prms[0]) })
                + $"; status 0x{(uint)prms[1]:X8}" + ((uint)prms[1] switch { 0xC0000001 => L.T(" (STATUS_UNSUCCESSFUL: falha genérica do driver)"), 0xC000009A => L.T(" (falta de recursos)"), 0xC0000010 => L.T(" (operação inválida)"), _ => "" });
        if (prms != null) inc.Technical[L.T("Parâmetros")] = string.Join(", ", prms.Select(p => $"0x{p:X}"));
        if (dump != null)
        {
            inc.Technical[L.T("Arquivo de dump")] = dump.FilePath;
            inc.Technical[L.T("Tipo de dump")] = L.T(dump.DumpKind);
            if (dump.SuspectDriver != null)
            {
                var drv = dump.Drivers.FirstOrDefault(x => x.Name.Equals(dump.SuspectDriver, StringComparison.OrdinalIgnoreCase));
                if (drv?.BuildDate is { } bd) inc.Technical[L.T("Data de compilação do driver")] = bd.ToString("yyyy-MM-dd") + (bd < DateTime.UtcNow.AddYears(-3) ? L.T(" (antigo: vale atualizar)") : "");
            }
            if (dump.Error != null) inc.Technical[L.T("Aviso da análise")] = L.T(dump.Error);
            var third = dump.Drivers.Where(x => !kb.IsCoreModule(x.Name) && kb.FindModule(x.Name) != null).Select(x => kb.Describe(x.Name)).Distinct().Take(25).ToList();
            if (third.Count > 0) inc.Technical[L.T("Drivers de terceiros carregados (conhecidos)")] = string.Join("; ", third);
        }
        return inc;
    }

    static bool IsVideo(uint code) => code is 0x116 or 0x117 or 0x119 or 0x141 or 0x10E or 0x193 or 0x1B0 or 0x1B8;

    // ------------------------------------------------------------------ Outros eventos

    public Incident? FromEvent(RawEvent e, bool includeUnknown = false)
    {
        string p = e.Provider;
        bool Is(string name, params int[] ids) => p.Equals(name, StringComparison.OrdinalIgnoreCase) && (ids.Length == 0 || ids.Contains(e.EventId));

        Incident? inc =
            IsBugCheckEvent(e) ? FromBugCheckEvent(e, null) :
            IsKernelPower41(e) ? KernelPower41(e) :
            IsUnexpectedShutdown(e) ? Simple(e, IncidentCategory.DesligamentoInesperado, Severity.Alta,
                L.T("O PC desligou de forma inesperada"),
                L.T("O Windows não foi desligado corretamente da última vez (queda de energia, travamento completo ou botão de energia segurado)."),
                Recs(L.T("Se o PC congelou antes de desligar, veja os outros problemas próximos deste horário."), L.T("Verifique a fonte e a temperatura se isso se repetir."))) :
            Is("Application Error", 1000) ? AppCrash(e) :
            Is("Application Hang", 1002) ? AppHang(e) :
            Is(".NET Runtime", 1026) ? DotNetCrash(e) :
            Is("Display", 4101) ? DisplayReset(e) :
            Is("nvlddmkm") && e.Level is 1 or 2 ? Simple(e, IncidentCategory.DriverVideo, Severity.Media,
                L.T("A placa de vídeo NVIDIA relatou um erro interno"),
                L.T("O driver da NVIDIA registrou um erro da GPU (código Xid). Costuma acontecer junto com tela preta, travadas em jogos ou reinício do driver."),
                Merge(kb.RecommendationsFor("nvlddmkm.sys")), culprit: "nvlddmkm.sys") :
            Is("Microsoft-Windows-WHEA-Logger") ? Whea(e) :
            (Is("disk") || Is("Disk")) && e.EventId is 7 or 11 or 51 or 153 ? DiskError(e) :
            (Is("Ntfs") || Is("Microsoft-Windows-Ntfs")) && e.EventId is 55 or 98 && e.Level is 1 or 2 or 3 ? Simple(e, IncidentCategory.Disco, Severity.Alta,
                L.T("Sistema de arquivos com erro (NTFS)"),
                L.T("O Windows encontrou dados corrompidos na estrutura de arquivos de um disco."),
                Recs(L.T("Faça backup dos arquivos importantes."), L.T("Rode como administrador: chkdsk C: /f (troque C: pela unidade afetada) e reinicie."), L.T("Verifique a saúde do disco com o CrystalDiskInfo."))) :
            (Is("stornvme", 11, 129) || Is("storahci", 129) || Is("iaStorAC", 129) || Is("iaStorA", 129) || Is("iaStorAVC", 129)) ? Simple(e, IncidentCategory.Disco, e.EventId == 11 ? Severity.Media : Severity.Baixa,
                L.T("O disco/SSD parou de responder e precisou ser reiniciado"),
                L.T("A controladora do disco não respondeu a tempo e o Windows reiniciou a comunicação. Uma vez isolada é tolerável; se repetir, causa travadas de alguns segundos e pode levar a telas azuis."),
                Merge(kb.RecommendationsFor($"{p}.sys"), L.T("Verifique o cabo SATA e troque de porta (se for disco SATA)."), L.T("Desative o gerenciamento de energia agressivo do SSD (Opções de Energia > PCI Express > Desativado).")),
                culprit: $"{p}.sys") :
            Is("Service Control Manager", 7031, 7034) ? ServiceCrash(e) :
            Is("Service Control Manager", 7000, 7009, 7011, 7023) ? ServiceStartFailed(e) :
            Is("Service Control Manager", 7024) && IsShutdownNoise(e) ? Benign(e, L.T("Serviço interrompido durante o desligamento"),
                L.T("O erro ocorreu porque o Windows estava desligando (código 0x8007045B). É normal.")) :
            Is("Microsoft-Windows-Windows Firewall With Advanced Security", 2042) || Is("Microsoft-Windows-Windows Firewall With Advanced Security", 2043) ? Benign(e,
                L.T("O Firewall não conseguiu ler uma configuração na inicialização"),
                L.T("Acontece no boot, antes de alguns componentes estarem prontos, e costuma ser inofensivo. Se o Firewall estiver funcionando (Segurança do Windows > Firewall mostra 'ativado'), pode ignorar. Se você usa antivírus de terceiros com firewall próprio, ele pode ser a causa.")) :
            Is("Microsoft-Windows-WindowsUpdateClient", 20) ? WindowsUpdateFailed(e) :
            (Is("Microsoft-Windows-Perflib") || Is("Perflib")) && e.EventId is 1008 or 1023 ? Benign(e,
                L.T("Contador de desempenho do Windows não carregou"),
                L.T("Um contador de desempenho (usado por ferramentas de monitoramento) não foi carregado. Não afeta o uso normal do PC. Para corrigir, rode como administrador: lodctr /R")) :
            (Is("VSS") || Is("Microsoft-Windows-Bits-Client")) && IsShutdownNoise(e) ? Benign(e,
                L.T("Serviço interrompido durante o desligamento"),
                L.T("O erro ocorreu porque o Windows estava desligando (código 0x8007045B). É normal.")) :
            Is("volsnap", 36) || Is("Microsoft-Windows-Volsnap", 36) ? Simple(e, IncidentCategory.Disco, Severity.Baixa,
                L.T("Pontos de restauração apagados por falta de espaço reservado"),
                L.T("O espaço reservado para cópias de sombra (usadas pelos pontos de restauração do sistema) está pequeno, e o Windows apagou cópias antigas."),
                Recs(L.T("Em Proteção do Sistema (sysdm.cpl > Proteção do Sistema > Configurar), aumente o 'Uso máximo' para 5% a 10% do disco."), L.T("Ou ignore, se você não usa pontos de restauração."))) :
            Is("Microsoft-Windows-WLAN-AutoConfig", 10002) ? WlanModule(e) :
            Is("Microsoft-Windows-DNS-Client", 1014) ? Benign(e, L.T("Tempo esgotado ao resolver um nome de site (DNS)"),
                L.T("Uma consulta de DNS não respondeu a tempo. Ocasional é normal; se a internet falha com frequência, troque o DNS (ex.: 1.1.1.1 ou 8.8.8.8) ou reinicie o roteador.")) :
            IsNoise(e) ? Benign(e, L.T("Aviso interno do Windows sem efeito prático ({0} {1})", e.Provider.Replace("Microsoft-Windows-", ""), e.EventId),
                L.T("Este aviso (ex.: permissões do DCOM 10016) aparece em praticamente todos os PCs e a própria Microsoft recomenda ignorá-lo.")) :
            Is("Service Control Manager", 7026) ? Simple(e, IncidentCategory.DriverFalhou, Severity.Media,
                L.T("Drivers não carregaram na inicialização"),
                L.T("Os seguintes drivers não puderam ser carregados: {0}.", e.Prop(0).Trim()),
                Recs(L.T("Se algum dispositivo parou de funcionar, reinstale o driver dele."), L.T("Se for de um programa desinstalado, pode ser ignorado."))) :
            Is("Microsoft-Windows-Kernel-PnP", 219) ? PnpDriverFailed(e) :
            Is("Microsoft-Windows-Resource-Exhaustion-Detector", 2004) ? Simple(e, IncidentCategory.Memoria, Severity.Media,
                L.T("O Windows ficou sem memória"),
                L.T("A memória (RAM + arquivo de paginação) quase acabou. Programas podem travar ou fechar sozinhos. A mensagem original lista os programas que mais consumiam memória."),
                Recs(L.T("Feche programas que consomem muita memória (navegador com muitas abas, jogos)."), L.T("Deixe o arquivo de paginação no modo automático (Sistema > Configurações avançadas > Desempenho > Memória virtual)."), L.T("Se acontece sempre, considere mais memória RAM."))) :
            Is("Microsoft-Windows-Kernel-Processor-Power", 37) ? Simple(e, IncidentCategory.Temperatura, Severity.Baixa,
                L.T("A velocidade do processador foi limitada pelo firmware"),
                L.T("A BIOS reduziu a velocidade da CPU, geralmente por temperatura alta ou limite de energia. Pode causar lentidão."),
                Recs(L.T("Limpe a poeira e verifique o cooler e a pasta térmica."), L.T("Em notebooks, use-o sobre superfície rígida e com o carregador original."))) :
            null;

        if (inc == null && includeUnknown && e.Level is 1 or 2 or 3)
            inc = Simple(e, IncidentCategory.Outro, Severity.Baixa,
                e.Level == 3 ? L.T("{0} registrou um aviso (ID {1})", e.Provider, e.EventId) : L.T("{0} registrou um erro (ID {1})", e.Provider, e.EventId),
                L.T("Erro ainda não classificado pela base de regras. A mensagem original está nos detalhes técnicos."),
                new List<string>());
        return inc;
    }

    Incident WlanModule(RawEvent e)
    {
        var all = string.Join(" ", e.Properties) + " " + e.Message;
        var dll = Regex.Match(all, @"[\w\-]+\.dll", RegexOptions.IgnoreCase) is { Success: true } m ? m.Value : null;
        string who = dll != null && kb.FindModule(dll) is { } mod ? L.T(" O módulo é {0}.", kb.Describe(dll)) : dll != null ? L.T(" O módulo é {0}.", dll) : "";
        var inc = Benign(e, L.T("Módulo de Wi-Fi reiniciado"),
            L.T("Um módulo de extensão do Wi-Fi (fornecido pelo fabricante da placa) parou e foi reiniciado.") + who +
            L.T(" Só merece atenção se o Wi-Fi está caindo; nesse caso, atualize o driver de Wi-Fi."));
        inc.Culprit = dll;
        return inc;
    }

    static bool IsShutdownNoise(RawEvent e)
    {
        var all = string.Join(" ", e.Properties) + " " + e.Message;
        return all.Contains("8007045B", StringComparison.OrdinalIgnoreCase) || all.Contains("0x45b", StringComparison.OrdinalIgnoreCase)
               || e.Properties.Any(p => p.Trim() is "1115" or "%%1115");
    }

    Incident Benign(RawEvent e, string title, string expl)
    {
        var inc = Simple(e, IncidentCategory.Outro, Severity.Baixa, title, expl, new List<string>());
        inc.Benign = true;
        return inc;
    }

    // Serviços nativos do Windows que falham com frequência sem consequência (nome interno e nomes exibidos em pt/en/ja).
    static readonly string[] HarmlessWindowsServices =
    {
        "MapsBroker", "Gerenciador de Mapas Baixados", "Downloaded Maps Manager", "ダウンロードされたマップ マネージャー",
        "RetailDemo", "Serviço de Demonstração de Varejo", "Retail Demo Service",
        "edgeupdate", "edgeupdatem", "Microsoft Edge Update Service",
        "gupdate", "gupdatem", "Google Update Service",
        "sppsvc", "Proteção de Software", "Software Protection",
        "TrustedInstaller", "Instalador de Módulos do Windows", "Windows Modules Installer",
        "BITS", "Serviço de Transferência Inteligente em Segundo Plano", "Background Intelligent Transfer Service"
    };

    Incident ServiceStartFailed(RawEvent e)
    {
        // 7000 e 7023: [0] serviço, [1] erro. 7009 e 7011: [0] tempo limite (ms), [1] serviço.
        string svc = e.EventId is 7009 or 7011 ? e.Prop(1) : e.Prop(0);
        if (string.IsNullOrWhiteSpace(svc) || svc.All(char.IsDigit))
            svc = e.Properties.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && !p.All(char.IsDigit)) ?? "desconhecido";
        bool harmless = HarmlessWindowsServices.Any(h => h.Equals(svc.Trim(), StringComparison.OrdinalIgnoreCase));
        var inc = Simple(e, IncidentCategory.Servico, Severity.Baixa,
            L.T("O serviço \"{0}\" não conseguiu iniciar", svc),
            harmless
                ? L.T("É um serviço do próprio Windows que falha com frequência sem consequência prática.")
                : L.T("Um serviço não iniciou ou não respondeu a tempo. Se tudo funciona normalmente, pode ser só um serviço de um programa desinstalado ou que demorou no boot."),
            harmless
                ? Recs(L.T("Pode ignorar. Se quiser parar o aviso, abra services.msc e deixe esse serviço em 'Manual' ou 'Desativado'."))
                : Recs(L.T("Se algo parou de funcionar, reinstale o programa dono do serviço."), L.T("Se o serviço é de um programa que você não usa mais, desinstale o programa."), L.T("Se é um tempo limite no boot (ex.: launcher de jogos), mude o serviço para 'Automático (atraso na inicialização)' em services.msc.")),
            culprit: svc);
        inc.Benign = harmless;
        return inc;
    }

    static readonly Dictionary<string, string> WuErrors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0x80073D02"] = "o aplicativo estava aberto/em uso durante a atualização. Feche-o (ou reinicie o PC) e o Windows tenta de novo sozinho.",
        ["0x80070643"] = "falha na instalação (comum em atualizações do Defender e do ambiente de recuperação). Normalmente o Windows reinstala depois; se repetir, use a solução de problemas do Windows Update.",
        ["0x800F0922"] = "falta espaço na partição reservada ou problema de conexão com o servidor. Verifique VPN e espaço livre.",
        ["0x80070002"] = "arquivos de atualização faltando. Rode a solução de problemas do Windows Update.",
        ["0x8024402C"] = "não conseguiu conectar ao servidor de atualizações (proxy/DNS).",
        ["0x80240034"] = "o download da atualização falhou. Tente novamente mais tarde."
    };

    Incident WindowsUpdateFailed(RawEvent e)
    {
        var all = string.Join(" ", e.Properties) + " " + e.Message;
        var code = Regex.Match(all, @"0x[0-9A-Fa-f]{8}") is { Success: true } m ? m.Value.ToUpperInvariant().Replace("0X", "0x") : null;
        string update = e.Properties.FirstOrDefault(p => p.Length > 12 && !p.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("{")) ?? L.T("uma atualização");
        string why = code != null && WuErrors.TryGetValue(code, out var w) ? L.T(w) : (L.T("o Windows tentará de novo automaticamente."));
        var inc = Simple(e, IncidentCategory.Outro, Severity.Baixa,
            L.T("Uma atualização do Windows falhou") + (code != null ? $" ({code})" : ""),
            L.T("Falhou ao instalar {0}: {1}", update, why),
            Recs(L.T("Se a mesma atualização falhar por vários dias, use Configurações > Sistema > Solução de problemas > Windows Update.")));
        if (code == "0x80073D02") inc.Benign = true;
        return inc;
    }

    static bool IsNoise(RawEvent e) =>
        (e.Provider.Equals("Microsoft-Windows-DistributedCOM", StringComparison.OrdinalIgnoreCase) && e.EventId is 10010 or 10016) ||
        e.Provider.Equals("Microsoft-Windows-Security-SPP", StringComparison.OrdinalIgnoreCase);

    Incident KernelPower41(RawEvent e)
    {
        uint code = (uint)ParseNum(e.Prop(0));
        ulong powerButton = ParseNum(e.Prop(6));
        if (code != 0)
        {
            var prms = new[] { ParseNum(e.Prop(1)), ParseNum(e.Prop(2)), ParseNum(e.Prop(3)), ParseNum(e.Prop(4)) };
            var inc = BuildBugCheck(e.TimeCreated, code, prms, null, false, L.T("Log System: Kernel-Power 41"));
            inc.Technical[L.T("Evento")] = L.T("Microsoft-Windows-Kernel-Power 41");
            return inc;
        }
        var recs = Recs(
            L.T("Se o PC desligou sozinho (sem você mexer): verifique a fonte de energia, cabos e a temperatura de CPU/GPU."),
            L.T("Se ele congelou e você segurou o botão: veja os outros eventos próximos deste horário (vídeo, disco)."),
            L.T("Desative a 'Inicialização rápida' do Windows e atualize a BIOS."));
        return Simple(e, IncidentCategory.DesligamentoInesperado, Severity.Alta,
            powerButton != 0 ? L.T("O PC foi desligado pelo botão de energia depois de travar") : L.T("O PC desligou ou reiniciou de repente, sem tela azul"),
            powerButton != 0
                ? L.T("O Windows não foi encerrado corretamente: o botão de energia foi pressionado/segurado, normalmente porque o PC congelou.")
                : L.T("O Windows não foi encerrado corretamente e não houve tela azul. As causas mais comuns são queda de energia, fonte com problema, superaquecimento ou um congelamento total que exigiu desligar na força."),
            recs);
    }

    Incident AppCrash(RawEvent e)
    {
        string app = e.Prop(0), appVer = e.Prop(1), module = e.Prop(3), modVer = e.Prop(4), excRaw = e.Prop(6), offset = e.Prop(7);
        uint exc = (uint)ParseHex(excRaw);
        var excInfo = kb.FindException(exc);
        var mod = kb.FindModule(module);
        bool moduleIsApp = string.Equals(Path.GetFileNameWithoutExtension(module), Path.GetFileNameWithoutExtension(app), StringComparison.OrdinalIgnoreCase);
        string appName = FriendlyApp(app);

        string cause;
        string? culprit = null;
        var recs = new List<string>();
        if (moduleIsApp || string.IsNullOrEmpty(module) || module.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            cause = L.T("O erro aconteceu dentro do próprio programa.");
        else if (mod != null && mod.Exclusive)
        {
            cause = string.IsNullOrEmpty(mod.Note) ? L.T("O erro aconteceu em {0}.", kb.Describe(module)) : L.T(mod.Note);
            culprit = module;
            recs.AddRange(kb.RecommendationsFor(module));
        }
        else if (mod != null && !mod.Core)
        {
            cause = L.T("O erro aconteceu em {0}, que é provavelmente o causador.", kb.Describe(module));
            culprit = module;
            recs.AddRange(kb.RecommendationsFor(module));
        }
        else if (mod != null && mod.Core)
            cause = L.T("O erro aconteceu em {0}. Isso normalmente significa que o programa passou dados errados para o Windows, não que o Windows esteja com defeito.", kb.Describe(module));
        else
        {
            cause = L.T("O erro aconteceu no componente {0}, que faz parte do programa ou foi injetado nele por outro software.", module);
            culprit = module;
        }

        bool exclusive = mod?.Exclusive == true;
        if (excInfo != null && !exclusive) recs.AddRange(excInfo.Recommendations.Select(L.T));
        if (mod != null && mod.Core) recs.AddRange(kb.RecommendationsFor(module).Where(r => !r.Contains("sfc")));
        if (!exclusive) recs.Add(L.T("Se o problema continuar, reinstale o {0}.", appName));

        var inc = Simple(e, IncidentCategory.TravamentoApp, Severity.Media,
            L.T("{0} fechou sozinho", appName) + (excInfo != null ? ": " + L.T(excInfo.Title) : "") + (culprit != null && mod != null ? L.T(" — causado por {0}", L.T(mod.Friendly)) : ""),
            (exclusive ? "" : (excInfo != null ? L.T(excInfo.Explanation) : L.T("O programa gerou o erro 0x{0:X8}.", exc)) + " ") + cause,
            recs, culprit ?? app);
        inc.Technical[L.T("Programa")] = $"{app} {appVer}";
        inc.Technical[L.T("Módulo com falha")] = $"{module} {modVer} (offset {offset})";
        inc.Technical[L.T("Código da exceção")] = $"0x{exc:X8}" + (excInfo != null ? $" ({excInfo.Name})" : "");
        if (!string.IsNullOrEmpty(e.Prop(10))) inc.Technical[L.T("Caminho do programa")] = e.Prop(10);
        if (!string.IsNullOrEmpty(e.Prop(11))) inc.Technical[L.T("Caminho do módulo")] = e.Prop(11);
        return inc;
    }

    Incident AppHang(RawEvent e)
    {
        string app = e.Prop(0);
        var inc = Simple(e, IncidentCategory.AppCongelou, Severity.Baixa,
            L.T("{0} parou de responder e foi fechado", FriendlyApp(app)),
            L.T("O programa congelou (a janela ficou 'Não está respondendo') e foi encerrado. Pode ser travamento interno do programa, disco lento ou falta de memória."),
            Recs(L.T("Se acontece sempre na mesma ação, atualize o programa."), L.T("Verifique se o disco não está em 100% de uso no Gerenciador de Tarefas."), L.T("Reinstale o {0} se continuar.", FriendlyApp(app))),
            culprit: app);
        inc.Technical[L.T("Programa")] = $"{app} {e.Prop(1)}";
        return inc;
    }

    static readonly Regex DotNetApp = new(@"Application:\s*(\S+)", RegexOptions.Compiled);
    static readonly Regex DotNetExc = new(@"(?:Exception Info|Informações da Exceção|例外情報):\s*([\w\.]+)", RegexOptions.Compiled);

    Incident DotNetCrash(RawEvent e)
    {
        var text = e.Prop(0) + "\n" + e.Message;
        var app = DotNetApp.Match(text) is { Success: true } a ? a.Groups[1].Value : L.T("Programa .NET");
        var exc = DotNetExc.Match(text) is { Success: true } x ? x.Groups[1].Value : null;
        string expl = exc switch
        {
            null => L.T("Um programa feito em .NET gerou um erro e fechou."),
            var s when s.EndsWith("FileNotFoundException") => L.T("O programa não encontrou um arquivo ou biblioteca de que precisa."),
            var s when s.EndsWith("UnauthorizedAccessException") => L.T("O programa não teve permissão para acessar um arquivo ou pasta."),
            var s when s.EndsWith("OutOfMemoryException") => L.T("O programa ficou sem memória."),
            var s when s.EndsWith("NullReferenceException") => L.T("Bug do programa: ele usou um dado que estava vazio."),
            var s when s.EndsWith("TypeInitializationException") || s.EndsWith("BadImageFormatException") => L.T("O programa não conseguiu carregar suas bibliotecas (versão do .NET ausente ou arquivo corrompido)."),
            var s when s.Contains("Xaml") || s.Contains("Markup") => L.T("Erro ao montar a interface do programa."),
            _ => L.T("Um programa .NET gerou o erro {0} e fechou.", exc)
        };
        var inc = Simple(e, IncidentCategory.TravamentoApp, Severity.Media,
            L.T("{0} (.NET) fechou sozinho", FriendlyApp(app)) + (exc != null ? $": {exc.Split('.').Last()}" : ""),
            expl,
            Recs(L.T("Atualize ou reinstale o programa."), L.T("Instale/repare o .NET Desktop Runtime ou o .NET Framework exigido pelo programa.")),
            culprit: app);
        if (exc != null) inc.Technical[L.T("Exceção .NET")] = exc;
        return inc;
    }

    Incident DisplayReset(RawEvent e)
    {
        string drv = e.Prop(0).Trim();
        if (!string.IsNullOrEmpty(drv) && !drv.Contains('.')) drv += ".sys";
        string friendly = string.IsNullOrEmpty(drv) ? L.T("driver de vídeo") : kb.Describe(drv);
        return Simple(e, IncidentCategory.DriverVideo, Severity.Media,
            L.T("O {0} parou de responder e foi reiniciado", friendly),
            L.T("A tela provavelmente piscou ou ficou preta por alguns segundos: a placa de vídeo travou e o Windows reiniciou o driver (TDR). Se acontecer com frequência, pode virar tela azul."),
            Merge(kb.RecommendationsFor(drv), kb.Kinds.TryGetValue("video", out var k) ? k.Recommendations.Select(L.T).ToArray() : Array.Empty<string>()),
            culprit: string.IsNullOrEmpty(drv) ? null : drv);
    }

    Incident Whea(RawEvent e)
    {
        var recsCpu = Recs(L.T("Desfaça overclock/undervolt (CPU e RAM) e desative XMP/EXPO para testar."), L.T("Atualize a BIOS e o driver de chipset."), L.T("Verifique as temperaturas com o HWiNFO."));
        return e.EventId switch
        {
            17 => Simple(e, IncidentCategory.Hardware, Severity.Baixa, L.T("Erro corrigido no barramento PCI Express"),
                L.T("Um dispositivo PCIe (placa de vídeo, SSD NVMe, Wi-Fi) teve um erro de comunicação que foi corrigido automaticamente. Em pequena quantidade é inofensivo."),
                Recs(L.T("Atualize a BIOS e o driver de chipset."), L.T("Se aparecer muitas vezes: em Opções de Energia > PCI Express > 'Gerenciamento de Energia do Estado de Link', escolha 'Desativado'."), L.T("Verifique se a placa de vídeo/SSD está bem encaixada."))),
            19 => Simple(e, IncidentCategory.Hardware, Severity.Media, L.T("Erro corrigido no processador"),
                L.T("O processador detectou e corrigiu um erro interno. Ocasional é tolerável; frequente indica instabilidade (overclock, undervolt, temperatura ou BIOS)."), recsCpu),
            47 => Simple(e, IncidentCategory.Hardware, Severity.Media, L.T("Erro corrigido na memória RAM"),
                L.T("A memória teve um erro que foi corrigido. Se repetir, a RAM pode estar instável ou com defeito."),
                Recs(L.T("Desative XMP/EXPO para testar."), L.T("Teste a RAM com o MemTest86."), L.T("Limpe os contatos dos pentes e troque de slot."))),
            18 or 1 => Simple(e, IncidentCategory.Hardware, Severity.Critica, L.T("Erro fatal de hardware"),
                L.T("Um componente de hardware (normalmente o processador ou a memória) relatou um erro que não pôde ser corrigido, o que geralmente derruba o sistema."),
                Merge(recsCpu.ToArray(), L.T("Se persistir sem overclock, o processador, a RAM ou a fonte podem estar com defeito."))),
            _ => Simple(e, IncidentCategory.Hardware, Severity.Media, L.T("O hardware relatou um erro"),
                L.T("O sistema de relatório de erros de hardware (WHEA) registrou um problema."), recsCpu)
        };
    }

    Incident DiskError(RawEvent e)
    {
        string dev = e.Prop(0);
        var (title, expl, sev) = e.EventId switch
        {
            7 => (L.T("Setor defeituoso encontrado no disco"), L.T("O disco tem uma área danificada (bad block). Isso indica desgaste ou falha física."), Severity.Alta),
            11 => (L.T("Erro de controladora no disco"), L.T("A comunicação com o disco falhou. Pode ser cabo, porta, controladora ou o próprio disco."), Severity.Media),
            51 => (L.T("Erro ao ler/gravar o arquivo de paginação"), L.T("Houve erro ao usar o disco durante uma operação de memória."), Severity.Media),
            _ => (L.T("Operação de disco precisou ser repetida"), L.T("O disco demorou ou falhou e o Windows repetiu a operação. Em excesso, causa travadas."), Severity.Media)
        };
        var inc = Simple(e, IncidentCategory.Disco, sev, $"{L.T(title)} ({dev})", expl,
            Recs(L.T("Faça backup dos arquivos importantes."), L.T("Verifique a saúde do disco com o CrystalDiskInfo (atributos de setores realocados/pendentes)."), L.T("Troque o cabo SATA/porta e atualize o firmware do SSD."), L.T("Rode chkdsk /r na unidade afetada.")));
        inc.Technical[L.T("Dispositivo")] = dev;
        return inc;
    }

    Incident ServiceCrash(RawEvent e)
    {
        string svc = e.Prop(0);
        return Simple(e, IncidentCategory.Servico, Severity.Baixa,
            L.T("O serviço \"{0}\" fechou inesperadamente", svc),
            L.T("Um serviço em segundo plano travou. O Windows normalmente o reinicia sozinho; só é um problema se acontecer muitas vezes ou se algo parou de funcionar."),
            Recs(L.T("Se o serviço for de um programa (ex.: launcher, driver de periférico), atualize ou reinstale esse programa."), L.T("Se for um serviço do Windows, rode sfc /scannow como administrador.")),
            culprit: svc);
    }

    Incident PnpDriverFailed(RawEvent e)
    {
        string drv = e.Properties.FirstOrDefault(x => x.Contains(@"\Driver\", StringComparison.OrdinalIgnoreCase)) ?? e.Prop(1);
        string dev = e.Properties.FirstOrDefault(x => x != drv && x.Contains('\\')) ?? e.Prop(0);
        string name = drv.Split('\\').Last();
        var inc = Simple(e, IncidentCategory.DriverFalhou, Severity.Baixa,
            L.T("O driver \"{0}\" não carregou para um dispositivo", name),
            L.T("Um driver não foi carregado para um dispositivo. Muitas vezes é inofensivo (dispositivo virtual ou desconectado); se algo não funciona, este pode ser o motivo."),
            Recs(L.T("Abra o Gerenciador de Dispositivos e veja se há dispositivo com ponto de exclamação amarelo."), L.T("Reinstale o driver do dispositivo pelo site do fabricante.")),
            culprit: name);
        inc.Technical[L.T("Dispositivo")] = dev;
        return inc;
    }

    // ------------------------------------------------------------------ utilidades

    Incident Simple(RawEvent e, IncidentCategory cat, Severity sev, string title, string expl, List<string> recs, string? culprit = null)
    {
        var inc = new Incident
        {
            Timestamp = e.TimeCreated,
            Category = cat,
            Severity = sev,
            Title = title,
            Explanation = expl,
            Recommendations = Dedup(recs),
            Culprit = string.IsNullOrWhiteSpace(culprit) ? null : culprit,
            Source = $"Log {e.LogName}: {e.Provider} {e.EventId}"
        };
        inc.Technical[L.T("Evento")] = $"{e.Provider} {e.EventId} (log {e.LogName})";
        if (!string.IsNullOrWhiteSpace(e.Message)) inc.Technical[L.T("Mensagem original")] = e.Message!.Trim();
        return inc;
    }

    static List<string> Recs(params string[] r) => r.ToList();
    static List<string> Merge(IEnumerable<string> a, params string[] b) => a.Concat(b).ToList();
    static List<string> Dedup(IEnumerable<string> r) => r.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();

    static ulong ParseHex(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    static ulong ParseNum(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return ParseHex(s);
        if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return v;
        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return unchecked((ulong)l);
        return 0;
    }

    static readonly Dictionary<string, string> KnownApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome.exe"] = "Google Chrome", ["msedge.exe"] = "Microsoft Edge", ["firefox.exe"] = "Firefox",
        ["explorer.exe"] = "Explorador de Arquivos", ["discord.exe"] = "Discord", ["steam.exe"] = "Steam",
        ["steamwebhelper.exe"] = "Steam (navegador interno)", ["obs64.exe"] = "OBS Studio", ["spotify.exe"] = "Spotify",
        ["winword.exe"] = "Microsoft Word", ["excel.exe"] = "Microsoft Excel", ["outlook.exe"] = "Outlook",
        ["powerpnt.exe"] = "PowerPoint", ["teams.exe"] = "Microsoft Teams", ["ms-teams.exe"] = "Microsoft Teams",
        ["searchhost.exe"] = "Pesquisa do Windows", ["shellexperiencehost.exe"] = "Menu Iniciar/Central de Ações",
        ["startmenuexperiencehost.exe"] = "Menu Iniciar", ["dwm.exe"] = "Gerenciador de Janelas do Windows",
        ["svchost.exe"] = "Serviço do Windows (svchost)", ["epicgameslauncher.exe"] = "Epic Games Launcher",
        ["code.exe"] = "Visual Studio Code", ["nvcontainer.exe"] = "Serviço NVIDIA", ["nvidia app.exe"] = "NVIDIA App",
        ["radeonsoftware.exe"] = "AMD Software", ["lghub.exe"] = "Logitech G Hub", ["icue.exe"] = "Corsair iCUE"
    };

    public static string FriendlyApp(string exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return L.T("Um programa");
        var file = Path.GetFileName(exe.Trim());
        return KnownApps.TryGetValue(file, out var n) ? L.T(n) : Path.GetFileNameWithoutExtension(file);
    }
}
