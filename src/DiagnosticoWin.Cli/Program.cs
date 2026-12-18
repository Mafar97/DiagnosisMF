using System.Text;
using DiagnosticoWin.Core.Analysis;
using DiagnosticoWin.Core.Dumps;
using DiagnosticoWin.Core.Localization;

// Uso:
//   diagnosismf-cli [dias]                -> relatório em Markdown dos últimos N dias (padrão 7)
//   diagnosismf-cli --dump arquivo.dmp    -> analisa um único minidump
//   --idioma en|es|ja|tl|zh-Hans|pt-BR    -> idioma da saída (padrão pt-BR)
Console.OutputEncoding = Encoding.UTF8;
var argList = args.ToList();
int li = argList.IndexOf("--idioma");
if (li >= 0 && li + 1 < argList.Count) { L.Language = argList[li + 1]; argList.RemoveRange(li, 2); }
args = argList.ToArray();
var svc = new DiagnosticService();

if (args.Length == 2 && args[0] == "--dump")
{
    var a = KernelDumpReader.Read(args[1], svc.Kb);
    var inc = svc.Diagnoser.FromDump(a, a.FilePath.Contains("LiveKernelReports", StringComparison.OrdinalIgnoreCase));
    Console.WriteLine(inc.Title);
    Console.WriteLine(inc.Explanation);
    foreach (var r in inc.Recommendations) Console.WriteLine(" - " + r);
    Console.WriteLine();
    Console.WriteLine(inc.TechnicalText);
    if (a.Error != null) Console.WriteLine(L.T("Aviso: ") + a.Error);
    Console.WriteLine(L.T("Drivers no dump: {0}", a.Drivers.Count));
    return;
}

int days = args.Length > 0 && int.TryParse(args[0], out var d) ? d : 7;
var result = svc.Scan(TimeSpan.FromDays(days), includeUnknown: args.Contains("--todos"));
Console.WriteLine(DiagnosticService.ToMarkdown(result, L.T("últimos {0} dias", days)));
