using DiagnosticoWin.Core.Localization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DiagnosticoWin.Core.Rules;

public sealed class CodeInfo
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string Explanation { get; set; } = "";
    public List<string> Recommendations { get; set; } = new();
}

public sealed class ModuleInfo
{
    /// <summary>Nome do arquivo; aceita curinga * (ex.: "netwtw*.sys").</summary>
    public string Match { get; set; } = "";
    public string Friendly { get; set; } = "";
    public string Vendor { get; set; } = "";
    /// <summary>video, audio, rede, wifi, armazenamento, antivirus, anticheat, chipset, usb, bluetooth, virtualizacao, sistema, runtime, programa...</summary>
    public string Kind { get; set; } = "";
    public bool Core { get; set; }
    /// <summary>Texto que explica o papel do módulo quando um programa trava nele.</summary>
    public string Note { get; set; } = "";
    /// <summary>Usar só as recomendações do módulo (as genéricas da exceção não se aplicam).</summary>
    public bool Exclusive { get; set; }
    public List<string> Recommendations { get; set; } = new();

    [JsonIgnore] internal Regex? Regex { get; set; }
}

public sealed class KindInfo
{
    public string Label { get; set; } = "";
    public List<string> Recommendations { get; set; } = new();
}

/// <summary>Base de conhecimento editável (knowledge.json) que traduz códigos técnicos em português.</summary>
public sealed class KnowledgeBase
{
    public Dictionary<string, CodeInfo> Bugchecks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, CodeInfo> Exceptions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ModuleInfo> Modules { get; set; } = new();
    public Dictionary<string, KindInfo> Kinds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> KernelItself { get; set; } = new();

    static readonly Lazy<KnowledgeBase> _default = new(LoadDefault);
    public static KnowledgeBase Default => _default.Value;

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static KnowledgeBase LoadDefault()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("DiagnosticoWin.Core.knowledge.json")
            ?? throw new InvalidOperationException("knowledge.json não encontrado");
        var kb = Load(s);

        // Regras extras do usuário: %AppData%\DiagnosticoWin\regras.json (mesmo formato; acrescenta/sobrescreve).
        try
        {
            var user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DiagnosticoWin", "regras.json");
            if (File.Exists(user))
            {
                using var us = File.OpenRead(user);
                kb.Merge(Load(us));
            }
        }
        catch { /* regras do usuário inválidas não devem impedir o app de abrir */ }
        return kb;
    }

    public static KnowledgeBase Load(Stream s)
    {
        var kb = JsonSerializer.Deserialize<KnowledgeBase>(s, JsonOpts) ?? new KnowledgeBase();
        kb.Normalize();
        return kb;
    }

    void Normalize()
    {
        Bugchecks = Bugchecks.ToDictionary(k => NormalizeCode(k.Key), v => v.Value, StringComparer.OrdinalIgnoreCase);
        Exceptions = Exceptions.ToDictionary(k => NormalizeCode(k.Key), v => v.Value, StringComparer.OrdinalIgnoreCase);
        Kinds = new Dictionary<string, KindInfo>(Kinds, StringComparer.OrdinalIgnoreCase);
        foreach (var m in Modules)
            m.Regex = new Regex("^" + Regex.Escape(m.Match).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    void Merge(KnowledgeBase other)
    {
        foreach (var kv in other.Bugchecks) Bugchecks[kv.Key] = kv.Value;
        foreach (var kv in other.Exceptions) Exceptions[kv.Key] = kv.Value;
        foreach (var kv in other.Kinds) Kinds[kv.Key] = kv.Value;
        Modules.InsertRange(0, other.Modules); // regras do usuário têm prioridade
        KernelItself.AddRange(other.KernelItself);
    }

    /// <summary>"0x0000009f", "9F", "159" (decimal) → "0x9F".</summary>
    public static string NormalizeCode(string code)
    {
        code = code.Trim();
        ulong v;
        if (code.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            v = Convert.ToUInt64(code[2..], 16);
        else if (code.All(char.IsDigit) && code.Length > 0)
            v = ulong.Parse(code);
        else
            v = Convert.ToUInt64(code, 16);
        return "0x" + v.ToString("X");
    }

    public CodeInfo? FindBugcheck(uint code) => Bugchecks.GetValueOrDefault("0x" + code.ToString("X"));
    public CodeInfo? FindException(uint code) => Exceptions.GetValueOrDefault("0x" + code.ToString("X"));

    public ModuleInfo? FindModule(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var name = FileName(fileName);
        return Modules.FirstOrDefault(m => m.Regex!.IsMatch(name));
    }

    public bool IsCoreModule(string name) => FindModule(name)?.Core == true;

    public bool IsKernelItself(string name) =>
        KernelItself.Any(k => string.Equals(k, FileName(name), StringComparison.OrdinalIgnoreCase));

    /// <summary>Nome do arquivo aceitando \ e / (caminhos do Windows mesmo fora do Windows).</summary>
    public static string FileName(string path) => path.Trim().Split('\\', '/').Last();

    /// <summary>"Driver de vídeo NVIDIA (nvlddmkm.sys)" ou só o nome do arquivo.</summary>
    public string Describe(string fileName)
    {
        var m = FindModule(fileName);
        var file = FileName(fileName);
        return m is null || string.IsNullOrEmpty(m.Friendly) ? file : $"{L.T(m.Friendly)} ({file})";
    }

    /// <summary>Recomendações do módulo + recomendações genéricas do tipo dele.</summary>
    public List<string> RecommendationsFor(string? fileName)
    {
        var list = new List<string>();
        var m = FindModule(fileName);
        if (m is null) return list;
        list.AddRange(m.Recommendations.Select(L.T));
        if (!string.IsNullOrEmpty(m.Kind) && Kinds.TryGetValue(m.Kind, out var k))
            list.AddRange(k.Recommendations.Select(L.T));
        return list;
    }
}
