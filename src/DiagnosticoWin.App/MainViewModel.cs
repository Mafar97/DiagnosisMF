using DiagnosticoWin.Core.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using DiagnosticoWin.Core.Analysis;
using DiagnosticoWin.Core.Models;

namespace DiagnosticoWin.App;

public sealed record PeriodOption(string Label, int Days);

/// <summary>Item de lista: chave interna (português) e texto exibido no idioma escolhido.</summary>
public sealed record Option(string Key, string Label);

public sealed class MainViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
    void Raise(params string[] names) { foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n)); }

    public PerformanceViewModel Perf { get; } = new();

    public List<PeriodOption> Periods { get; } = new()
    {
        new(L.T("Últimas 24 horas"), 1), new(L.T("Últimos 7 dias"), 7), new(L.T("Últimos 30 dias"), 30), new(L.T("Últimos 90 dias"), 90)
    };

    public const string FilterAll = "Todos os problemas";
    public const string FilterSerious = "Só os graves";
    public List<Option> Filters { get; } = new[] { FilterAll, FilterSerious, "Telas azuis e desligamentos", "Programas", "Drivers e hardware", "Disco" }
        .Select(k => new Option(k, L.T(k))).ToList();

    public ObservableCollection<IncidentItem> Items { get; } = new();
    List<Incident> all = new();

    PeriodOption selectedPeriod = null!;
    public PeriodOption SelectedPeriod { get => selectedPeriod; set { Set(ref selectedPeriod, value); PeriodChanged?.Invoke(); } }
    public event Action? PeriodChanged;
    public event Action? ShowUnknownChanged;

    string selectedFilter = FilterAll;
    public string SelectedFilter { get => selectedFilter; set { Set(ref selectedFilter, value); ApplyFilter(); } }

    string search = "";
    public string Search { get => search; set { Set(ref search, value); ApplyFilter(); } }

    bool showUnknown;
    public bool ShowUnknown { get => showUnknown; set { Set(ref showUnknown, value); ShowUnknownChanged?.Invoke(); } }

    bool busy;
    public bool Busy { get => busy; set { Set(ref busy, value); Raise(nameof(NotBusy), nameof(ShowEmpty), nameof(EmptyText)); } }
    public bool NotBusy => !Busy;

    string status = "";
    public string Status { get => status; set => Set(ref status, value); }

    string subtitle = L.T("Tela azul, travamentos e drivers explicados em português");
    public string Subtitle { get => subtitle; set => Set(ref subtitle, value); }

    bool monitor;
    public bool Monitor { get => monitor; set { Set(ref monitor, value); MonitorChanged?.Invoke(value); } }
    public event Action<bool>? MonitorChanged;

    public List<Option> Languages { get; } = L.Languages.Select(l => new Option(l.Code, l.Name)).ToList();
    string language = L.Language;
    public string Language { get => language; set { if (language == value) return; Set(ref language, value); LanguageChanged?.Invoke(value); } }
    public event Action<string>? LanguageChanged;

    public bool StartWithWindows
    {
        get { try { return Settings.StartWithWindows; } catch { return false; } }
        set { try { Settings.StartWithWindows = value; } catch (Exception ex) { Status = L.T("Não foi possível alterar a inicialização: ") + ex.Message; } Raise(nameof(StartWithWindows)); }
    }

    bool updateAvailable;
    public bool UpdateAvailable { get => updateAvailable; set => Set(ref updateAvailable, value); }
    string updateText = "";
    public string UpdateText { get => updateText; set => Set(ref updateText, value); }
    bool updating;
    public bool Updating { get => updating; set { Set(ref updating, value); Raise(nameof(NotUpdating)); } }
    public bool NotUpdating => !Updating;
    public string VersionText => $"v{Updater.Current}";

    bool showAdminHint;
    public bool ShowAdminHint { get => showAdminHint; set => Set(ref showAdminHint, value); }

    public int CountBsod => Count(IncidentCategory.TelaAzul);
    public int CountShutdown => Count(IncidentCategory.DesligamentoInesperado);
    public int CountApps => Count(IncidentCategory.TravamentoApp, IncidentCategory.AppCongelou);
    public int CountDrivers => Count(IncidentCategory.DriverVideo, IncidentCategory.DriverFalhou, IncidentCategory.Hardware,
                                     IncidentCategory.Disco, IncidentCategory.Temperatura);
    int Count(params IncidentCategory[] c) => all.Where(i => c.Contains(i.Category)).Sum(i => i.Occurrences);

    public bool ShowEmpty => Busy || Items.Count == 0;
    public string EmptyText => Busy ? L.T("Examinando os logs e os arquivos de tela azul...") :
        all.Count == 0 ? L.T("Nenhum problema encontrado neste período. 🎉") : L.T("Nenhum problema corresponde ao filtro.");

    public IReadOnlyList<Incident> All => all;

    public void SetIncidents(List<Incident> incidents)
    {
        all = incidents;
        ApplyFilter();
        Raise(nameof(CountBsod), nameof(CountShutdown), nameof(CountApps), nameof(CountDrivers));
    }

    /// <summary>Adiciona um problema detectado ao vivo, agrupando com um igual se já existir.</summary>
    public void AddLive(Incident inc)
    {
        var same = all.FirstOrDefault(i => i.Category == inc.Category && i.Title == inc.Title && i.Culprit == inc.Culprit);
        if (same != null) { all.Remove(same); inc.Occurrences = same.Occurrences + 1; }
        all.Insert(0, inc);
        SetIncidents(all);
    }

    void ApplyFilter()
    {
        IEnumerable<Incident> q = all;
        q = SelectedFilter switch
        {
            FilterSerious => q.Where(i => i.Severity >= Severity.Alta),
            "Telas azuis e desligamentos" => q.Where(i => i.Category is IncidentCategory.TelaAzul or IncidentCategory.DesligamentoInesperado),
            "Programas" => q.Where(i => i.Category is IncidentCategory.TravamentoApp or IncidentCategory.AppCongelou),
            "Drivers e hardware" => q.Where(i => i.Category is IncidentCategory.DriverVideo or IncidentCategory.DriverFalhou or IncidentCategory.Hardware or IncidentCategory.Temperatura),
            "Disco" => q.Where(i => i.Category == IncidentCategory.Disco),
            _ => q
        };
        if (!string.IsNullOrWhiteSpace(Search))
        {
            var s = Search.Trim();
            q = q.Where(i => i.Title.Contains(s, StringComparison.OrdinalIgnoreCase)
                          || (i.Culprit?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false)
                          || i.TechnicalText.Contains(s, StringComparison.OrdinalIgnoreCase));
        }
        Items.Clear();
        foreach (var i in q) Items.Add(new IncidentItem(i));
        Raise(nameof(ShowEmpty), nameof(EmptyText));
    }
}
