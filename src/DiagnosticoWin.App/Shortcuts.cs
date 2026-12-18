using DiagnosticoWin.Core.Localization;
using System;
using System.IO;

namespace DiagnosticoWin.App;

/// <summary>Atalhos do Diagnosis MF no Menu Iniciar e na Área de Trabalho (apontam para o exe atual).</summary>
public static class Shortcuts
{
    const string Name = "Diagnosis MF.lnk";

    static string StartMenuPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name);
    static string DesktopPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name);

    /// <summary>
    /// Menu Iniciar: sempre garante (e corrige se o app mudou de pasta).
    /// Área de Trabalho: só na primeira vez, para não recriar um atalho que o usuário apagou.
    /// </summary>
    public static void Ensure(Settings settings)
    {
        string? exe = Environment.ProcessPath;
        if (exe == null) return;
        try { Create(StartMenuPath, exe); } catch { }
        if (!settings.DesktopShortcutCreated)
        {
            try { Create(DesktopPath, exe); } catch { }
            settings.DesktopShortcutCreated = true;
            settings.Save();
        }
        else if (File.Exists(DesktopPath))
        {
            try { Create(DesktopPath, exe); } catch { } // mantém apontando para o exe atual
        }
    }

    public static void CreateDesktop()
    {
        if (Environment.ProcessPath is { } exe) Create(DesktopPath, exe);
    }

    static void Create(string lnk, string exe)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException(L.T("WScript.Shell indisponível"));
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic sc = shell.CreateShortcut(lnk);
            if (File.Exists(lnk) && string.Equals((string)sc.TargetPath, exe, StringComparison.OrdinalIgnoreCase)) return;
            sc.TargetPath = exe;
            sc.WorkingDirectory = Path.GetDirectoryName(exe);
            sc.IconLocation = exe + ",0";
            sc.Description = L.T("Diagnosis MF: telas azuis, travamentos e drivers explicados em português");
            sc.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }
}
