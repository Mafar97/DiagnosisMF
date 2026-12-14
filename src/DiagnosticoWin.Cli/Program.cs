using System.Text;
using DiagnosticoWin.Core.Analysis;
using DiagnosticoWin.Core.Dumps;

// Uso:
//   diagnosismf-cli [dias]                -> relatório em Markdown dos últimos N dias (padrão 7)
//   diagnosismf-cli --dump arquivo.dmp    -> analisa um único minidump
Console.OutputEncoding = Encoding.UTF8;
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
    if (a.Error != null) Console.WriteLine("Aviso: " + a.Error);
    Console.WriteLine($"Drivers no dump: {a.Drivers.Count}");
    return;
}

int days = args.Length > 0 && int.TryParse(args[0], out var d) ? d : 7;
var result = svc.Scan(TimeSpan.FromDays(days), includeUnknown: args.Contains("--todos"));
Console.WriteLine(DiagnosticService.ToMarkdown(result, $"últimos {days} dias"));
