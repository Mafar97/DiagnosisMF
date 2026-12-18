using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace DiagnosticoWin.App;

public sealed class Settings
{
    public DateTime LastSeen { get; set; } = DateTime.MinValue;
    public int PeriodDays { get; set; } = 7;
    public bool Monitor { get; set; } = true;
    public bool ShowUnknown { get; set; }
    public bool AutoCheckUpdates { get; set; } = true;
    public bool DesktopShortcutCreated { get; set; }
    public string Language { get; set; } = "pt-BR";
    public DateTime LastUpdateCheck { get; set; } = DateTime.MinValue;

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DiagnosticoWin");
    static string FilePath => Path.Combine(Dir, "config.json");

    public static Settings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "DiagnosisMF";
    const string OldRunName = "DiagnosticoWin";

    /// <summary>Versões antigas gravavam "DiagnosticoWin" apontando para o exe antigo: troca pelo novo.</summary>
    public static void MigrateRunKey()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (k?.GetValue(OldRunName) == null) return;
            k.DeleteValue(OldRunName, false);
            k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --bandeja");
        }
        catch { }
    }

    public static bool StartWithWindows
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(RunName) != null;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --bandeja");
            else k.DeleteValue(RunName, false);
        }
    }
}
