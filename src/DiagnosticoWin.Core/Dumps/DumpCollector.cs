using DiagnosticoWin.Core.Localization;
using DiagnosticoWin.Core.Models;
using DiagnosticoWin.Core.Rules;

namespace DiagnosticoWin.Core.Dumps;

public static class DumpCollector
{
    public static IEnumerable<string> DefaultFolders()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(win)) win = @"C:\Windows";
        yield return Path.Combine(win, "Minidump");
        yield return Path.Combine(win, "LiveKernelReports"); // travamentos de vídeo/USB sem tela azul
    }

    /// <summary>Lê todos os dumps recentes. Pastas sem permissão (precisa de administrador) são registradas em <paramref name="warnings"/>.</summary>
    public static List<DumpAnalysis> Collect(DateTime since, KnowledgeBase kb, List<string> warnings, IEnumerable<string>? folders = null)
    {
        var list = new List<DumpAnalysis>();
        foreach (var folder in folders ?? DefaultFolders())
        {
            if (!Directory.Exists(folder)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder, "*.dmp", SearchOption.AllDirectories).ToList();
            }
            catch (UnauthorizedAccessException)
            {
                warnings.Add(L.T("Sem permissão para ler {0}. Abra o app como administrador para analisar os dumps.", folder));
                continue;
            }
            catch (Exception ex) { warnings.Add($"{folder}: {ex.Message}"); continue; }

            foreach (var f in files)
            {
                try
                {
                    if (File.GetLastWriteTime(f) < since) continue;
                    if (new FileInfo(f).Length > 64L * 1024 * 1024 && !f.Contains("Minidump", StringComparison.OrdinalIgnoreCase))
                        continue; // LiveKernelReports grandes: só o cabeçalho interessaria, pulamos por desempenho
                    list.Add(KernelDumpReader.Read(f, kb));
                }
                catch (UnauthorizedAccessException)
                {
                    warnings.Add(L.T("Sem permissão para ler {0}. Abra o app como administrador.", Path.GetFileName(f)));
                }
                catch (Exception ex) { warnings.Add($"{Path.GetFileName(f)}: {ex.Message}"); }
            }
        }
        return list;
    }
}
