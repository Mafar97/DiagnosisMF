using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace DiagnosticoWin.Core.Localization;

/// <summary>
/// Tradução no estilo gettext: o texto em português é a chave. Cada idioma tem um catálogo
/// (lang/xx.json, embutido) que mapeia o texto em português para o traduzido. Sem tradução, fica o português.
/// </summary>
public static class L
{
    public static readonly (string Code, string Name)[] Languages =
    {
        ("pt-BR", "Português (Brasil)"),
        ("en", "English"),
        ("es", "Español"),
        ("ja", "日本語"),
        ("tl", "Tagalog"),
        ("zh-Hans", "简体中文")
    };

    static string language = "pt-BR";
    static Dictionary<string, string> catalog = new();

    public static string Language
    {
        get => language;
        set
        {
            var code = Languages.Any(l => l.Code == value) ? value : "pt-BR";
            language = code;
            catalog = code == "pt-BR" ? new() : LoadCatalog(code);
            try { Culture = CultureInfo.GetCultureInfo(code == "tl" ? "fil-PH" : code); }
            catch (CultureNotFoundException) { Culture = CultureInfo.InvariantCulture; }
        }
    }

    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Formato curto de data/hora do idioma (ex.: 14/12/2026 10:20 ou 2026/12/14 10:20).</summary>
    public static string DateTimeFormat => language is "ja" or "zh-Hans" ? "yyyy/MM/dd HH:mm" : language == "en" ? "yyyy-MM-dd HH:mm" : "dd/MM/yyyy HH:mm";
    public static string ShortDateTimeFormat => language is "ja" or "zh-Hans" or "en" ? "MM/dd HH:mm" : "dd/MM HH:mm";

    public static Dictionary<string, string> LoadCatalog(string code)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"DiagnosticoWin.Core.lang.{code}.json");
        if (s == null) return new();
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? new();
    }

    public static string T(string pt) => pt.Length > 0 && catalog.TryGetValue(pt, out var t) && t.Length > 0 ? t : pt;

    public static string T(string pt, params object?[] args)
    {
        try { return string.Format(Culture, T(pt), args); }
        catch (FormatException) { return string.Format(CultureInfo.InvariantCulture, pt, args); }
    }
}
