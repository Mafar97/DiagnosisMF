using DiagnosticoWin.Core.Localization;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace DiagnosticoWin.App;

public sealed record UpdateInfo(Version Version, string Tag, string DownloadUrl, string AssetName, string Notes);

/// <summary>
/// Atualização pelo GitHub Releases de Mafar97/DiagnosisMFR: procura um .zip (ou .exe) na release mais recente,
/// baixa, troca o DiagnosisMF.exe (o Windows deixa renomear um exe em uso) e reabre o app.
/// </summary>
public static class Updater
{
    const string Repo = "Mafar97/DiagnosisMFR";
    // O app se chama Diagnosis MFR, mas o exe mantém o nome: a 0.8.0 e anteriores só instalam um zip que tenha DiagnosisMF.exe.
    const string ExeName = "DiagnosisMF.exe";
    const string CliName = "diagnosismf-cli.exe";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("DiagnosisMF-Updater");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }
    }

    /// <summary>Devolve a atualização disponível (ou null) e uma frase explicando o resultado.</summary>
    public static async Task<(UpdateInfo? info, string message)> CheckAsync()
    {
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            return (null, L.T("Ainda não há nenhuma versão publicada nas Releases do GitHub (rascunhos e pré-lançamentos não contam)."));
        if ((int)resp.StatusCode == 403)
            return (null, L.T("O GitHub limitou as consultas por agora. Tente de novo em uma hora."));
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!TryParseVersion(tag, out var latest))
            return (null, L.T("A release mais recente tem a tag \"{0}\", que não é um número de versão (use algo como v0.6.0).", tag));
        if (latest <= Current)
            return (null, L.T("Você já está na versão mais recente (instalada v{0}, publicada {1}).", Current, tag));

        var assets = root.GetProperty("assets").EnumerateArray()
            .Select(a => (name: a.GetProperty("name").GetString() ?? "", url: a.GetProperty("browser_download_url").GetString() ?? ""))
            .ToList();
        // Preferência: zip com "DiagnosisMF" no nome; depois o exe solto; depois qualquer zip (o conteúdo é conferido ao instalar).
        var asset = assets.FirstOrDefault(a => a.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && a.name.Contains("DiagnosisMF", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(asset.url))
            asset = assets.FirstOrDefault(a => a.name.Equals(ExeName, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(asset.url))
            asset = assets.FirstOrDefault(a => a.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(asset.url))
            return (null, L.T("A release {0} existe, mas não tem o zip do app anexado.", tag));

        string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return (new UpdateInfo(latest, tag, asset.url, asset.name, notes), L.T("Nova versão {0} encontrada.", tag));
    }

    public static bool TryParseVersion(string tag, out Version v)
    {
        var s = tag.Trim().TrimStart('v', 'V');
        int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0) s = s[..cut];
        if (Version.TryParse(s, out var parsed))
        {
            v = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
            return true;
        }
        v = new Version(0, 0, 0);
        return false;
    }

    /// <summary>Baixa e instala. Depois disso o chamador deve fechar o app; o novo já foi aberto.</summary>
    public static async Task InstallAsync(UpdateInfo info, IProgress<string>? progress = null)
    {
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException(L.T("Caminho do app desconhecido."));
        string dir = Path.GetDirectoryName(exePath)!;
        string work = Path.Combine(Path.GetTempPath(), "DiagnosisMF-update-" + info.Tag);
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);

        progress?.Report(L.T("Baixando {0}...", info.AssetName));
        string download = Path.Combine(work, info.AssetName);
        await using (var src = await Http.GetStreamAsync(info.DownloadUrl))
        await using (var dst = File.Create(download))
            await src.CopyToAsync(dst);

        string newExe, newCli;
        if (download.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report("Extraindo...");
            var outDir = Path.Combine(work, "x");
            ZipFile.ExtractToDirectory(download, outDir);
            newExe = Directory.EnumerateFiles(outDir, ExeName, SearchOption.AllDirectories).FirstOrDefault()
                     ?? throw new InvalidOperationException(L.T("o zip {0} da release {1} não contém {2} (é um pacote antigo?).", info.AssetName, info.Tag, ExeName));
            newCli = Directory.EnumerateFiles(outDir, CliName, SearchOption.AllDirectories).FirstOrDefault() ?? "";
        }
        else { newExe = download; newCli = ""; }

        progress?.Report("Instalando...");
        // Um exe em execução não pode ser sobrescrito, mas pode ser renomeado.
        string target = Path.Combine(dir, ExeName);
        Replace(target, newExe);
        if (newCli != "") Replace(Path.Combine(dir, CliName), newCli);

        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = dir, Arguments = "--atualizado" });
    }

    static void Replace(string target, string source)
    {
        string old = target + ".old";
        if (File.Exists(old)) File.Delete(old);
        if (File.Exists(target)) File.Move(target, old);
        File.Copy(source, target, overwrite: true);
    }

    /// <summary>Apaga sobras da atualização anterior (DiagnosisMF.exe.old).</summary>
    public static void CleanupOld()
    {
        try
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath);
            if (dir == null) return;
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe.old"))
                try { File.Delete(f); } catch { }
        }
        catch { }
    }
}
