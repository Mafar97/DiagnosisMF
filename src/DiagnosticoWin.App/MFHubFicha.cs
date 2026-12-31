using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DiagnosticoWin.Core.Models;

namespace DiagnosticoWin.App;

/// <summary>Deixa para o MFHub (barra do Windows) os 3 últimos problemas. Se falhar, o app segue normal.</summary>
static class MFHubFicha
{
    static string Pasta => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MFHub", "apps");

    public static void Publicar(IEnumerable<Incident> todos, DateTime examinado, string versao)
    {
        try
        {
            var ficha = new
            {
                formato = 1, id = "diagnosismf", nome = "DiagnosisMFR", versao, exe = Environment.ProcessPath, cor = "#1E40AF",
                examinado = new DateTimeOffset(examinado),
                avisos = todos.Where(i => !i.Benign).OrderByDescending(i => i.Timestamp).Take(3).Select(i => new
                {
                    titulo = i.Title,
                    tipo = i.CategoryLabel,
                    gravidade = i.Severity.ToString().ToLowerInvariant(),   // critica, alta, media, baixa
                    quando = new DateTimeOffset(i.Timestamp),
                    vezes = i.Occurrences
                }).ToList(),
                opcoes = Array.Empty<object>()
            };
            Directory.CreateDirectory(Pasta);
            var tmp = Path.Combine(Pasta, "diagnosismf.tmp");
            File.WriteAllText(tmp, JsonSerializer.Serialize(ficha, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, Path.Combine(Pasta, "diagnosismf.json"), true);
        }
        catch { }
    }
}
