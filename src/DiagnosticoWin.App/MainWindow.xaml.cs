using DiagnosticoWin.Core.Localization;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DiagnosticoWin.Core.Analysis;
using DiagnosticoWin.Core.Collectors;
using DiagnosticoWin.Core.Models;
using DiagnosticoWin.Core.Monitoring;
using Forms = System.Windows.Forms;

namespace DiagnosticoWin.App;

public partial class MainWindow : Window
{
    readonly MainViewModel vm = new();
    readonly DiagnosticService service = new();
    readonly Settings settings = Settings.Load();
    readonly Forms.NotifyIcon tray;
    EventMonitor? monitor;
    ScanResult? last;
    bool reallyExit;
    DispatcherTimer? rescanTimer;
    PerfSampler? sampler;
    readonly PerfAggregator perfAgg = new(TimeSpan.FromMinutes(5));
    readonly PerfStore perfStore = new(PerfStore.DefaultFolder, keepDays: 10);
    readonly object perfLock = new();

    public MainWindow(bool startHidden)
    {
        InitializeComponent();
        DataContext = vm;

        vm.ShowAdminHint = !IsAdmin();
        vm.SelectedPeriod = vm.Periods.FirstOrDefault(p => p.Days == settings.PeriodDays) ?? vm.Periods[1];
        vm.ShowUnknown = settings.ShowUnknown;
        vm.PeriodChanged += () => { settings.PeriodDays = vm.SelectedPeriod.Days; settings.Save(); _ = ScanAsync(); };
        vm.ShowUnknownChanged += () => { settings.ShowUnknown = vm.ShowUnknown; settings.Save(); _ = ScanAsync(); };
        vm.MonitorChanged += SetMonitoring;
        vm.LanguageChanged += ChangeLanguage;

        tray = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Diagnosis MFR",
            Visible = true,
            ContextMenuStrip = new Forms.ContextMenuStrip()
        };
        tray.ContextMenuStrip.Items.Add(L.T("Abrir"), null, (_, _) => ShowFromTray());
        tray.ContextMenuStrip.Items.Add(L.T("Examinar agora"), null, (_, _) => { ShowFromTray(); _ = ScanAsync(); });
        tray.ContextMenuStrip.Items.Add(L.T("Criar atalho na Área de Trabalho"), null, (_, _) =>
        {
            try { Shortcuts.CreateDesktop(); Notify("Diagnosis MFR", L.T("Atalho criado na Área de Trabalho."), Forms.ToolTipIcon.Info); }
            catch (Exception ex) { Notify("Diagnosis MFR", L.T("Não foi possível criar o atalho: ") + ex.Message, Forms.ToolTipIcon.Warning); }
        });
        tray.ContextMenuStrip.Items.Add(L.T("Sair"), null, (_, _) => ExitApp());
        tray.DoubleClick += (_, _) => ShowFromTray();
        tray.BalloonTipClicked += (_, _) => ShowFromTray();

        vm.Monitor = settings.Monitor;
        Updater.CleanupOld();
        Shortcuts.Ensure(settings);
        StartPerformance();
        Loaded += async (_, _) => await ScanAsync();
        if (settings.AutoCheckUpdates && DateTime.Now - settings.LastUpdateCheck > TimeSpan.FromHours(12))
            _ = CheckUpdatesAsync(silent: true);
        if (startHidden) _ = ScanAsync(notifyNewSinceLastRun: true);
    }

    static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var s = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))?.Stream;
            if (s != null) return new System.Drawing.Icon(s);
        }
        catch { }
        return System.Drawing.SystemIcons.Information;
    }

    static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    async Task ScanAsync(bool notifyNewSinceLastRun = false)
    {
        if (vm.Busy) return;
        vm.Busy = true;
        vm.Status = L.T("Examinando...");
        try
        {
            var period = TimeSpan.FromDays(vm.SelectedPeriod.Days);
            bool unknown = vm.ShowUnknown;
            last = await Task.Run(() => service.Scan(period, unknown));
            vm.SetIncidents(last.Incidents);
            MFHubFicha.Publicar(vm.All, last.ScannedAt, Updater.Current.ToString());
            vm.Subtitle = L.T("Último exame: {0} · {1}", last.ScannedAt.ToString(L.DateTimeFormat), vm.SelectedPeriod.Label);
            vm.Status = L.T("{0} eventos e {1} arquivos de dump analisados.", last.EventsRead, last.DumpsRead) +
                        (last.IgnoredSummary != null ? "  " + last.IgnoredSummary : "") +
                        (last.Warnings.Count > 0 ? L.T("  Aviso: ") + string.Join(" ", last.Warnings.Take(2)) : "");

            if (notifyNewSinceLastRun && settings.LastSeen > DateTime.MinValue)
            {
                var news = last.Incidents.Where(i => i.Timestamp > settings.LastSeen && i.Severity >= Severity.Alta).ToList();
                if (news.Count > 0)
                    Notify(news.Count == 1 ? news[0].CategoryLabel : L.T("{0} problemas graves desde a última vez", news.Count),
                           news[0].Title, Forms.ToolTipIcon.Warning);
            }
            settings.LastSeen = DateTime.Now;
            settings.Save();
        }
        catch (Exception ex)
        {
            vm.Status = L.T("Erro ao examinar: ") + ex.Message;
        }
        finally { vm.Busy = false; }
    }

    void SetMonitoring(bool on)
    {
        settings.Monitor = on;
        settings.Save();
        monitor?.Dispose();
        monitor = null;
        if (!on) return;
        try
        {
            monitor = new EventMonitor();
            monitor.EventArrived += OnLiveEvent;
            monitor.Start();
        }
        catch (Exception ex) { vm.Status = L.T("Não foi possível monitorar em tempo real: ") + ex.Message; }
    }

    void OnLiveEvent(RawEvent e)
    {
        var inc = service.Diagnoser.FromEvent(e, vm.ShowUnknown);
        if (inc == null) return;
        Dispatcher.BeginInvoke(() =>
        {
            // Telas azuis e desligamentos precisam ser ligados ao minidump: refazemos o exame completo.
            if (inc.Category is IncidentCategory.TelaAzul or IncidentCategory.DesligamentoInesperado)
                ScheduleRescan();
            else
            {
                vm.AddLive(inc);
                MFHubFicha.Publicar(vm.All, DateTime.Now, Updater.Current.ToString());
            }

            if (inc.Severity >= Severity.Media)
                Notify(inc.CategoryLabel, inc.Title, inc.Severity >= Severity.Alta ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        });
    }

    void ScheduleRescan()
    {
        rescanTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        rescanTimer.Stop();
        rescanTimer.Tick -= RescanTick;
        rescanTimer.Tick += RescanTick;
        rescanTimer.Start();
    }

    void RescanTick(object? s, EventArgs e) { rescanTimer!.Stop(); _ = ScanAsync(); }

    void Notify(string title, string text, Forms.ToolTipIcon icon)
    {
        if (text.Length > 250) text = text[..247] + "...";
        tray.ShowBalloonTip(8000, title, text, icon);
    }

    // ------------------------------------------------------------ botões

    async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    void Export_Click(object sender, RoutedEventArgs e)
    {
        if (last == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"diagnostico-windows-{DateTime.Now:yyyy-MM-dd-HHmm}.md",
            Filter = L.T("Relatório (*.md)|*.md|Texto (*.txt)|*.txt")
        };
        if (dlg.ShowDialog(this) != true) return;
        var report = new ScanResult
        {
            Incidents = vm.Items.Select(i => i.Model).ToList(),
            Warnings = last.Warnings, Ignored = last.Ignored, ShowsAll = last.ShowsAll, EventsRead = last.EventsRead, DumpsRead = last.DumpsRead, ScannedAt = last.ScannedAt
        };
        File.WriteAllText(dlg.FileName, DiagnosticService.ToMarkdown(report, vm.SelectedPeriod.Label.ToLowerInvariant()));
        vm.Status = L.T("Relatório salvo em ") + dlg.FileName;
    }

    void CopyDetails_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is IncidentItem item)
        {
            Clipboard.SetText(item.Title + Environment.NewLine + item.Technical);
            vm.Status = L.T("Detalhes copiados.");
        }
    }

    void Elevate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            ExitApp();
        }
        catch (Win32Exception) { /* o usuário recusou o UAC */ }
    }

    // ------------------------------------------------------------ desempenho

    void StartPerformance()
    {
        try { perfStore.Cleanup(DateTime.Now); } catch { }
        vm.Perf.PeriodChanged += LoadPerfHistory;
        LoadPerfHistory();
        try
        {
            sampler = new PerfSampler(TimeSpan.FromSeconds(5));
            sampler.Sampled += OnPerfSample;
            sampler.Start();
        }
        catch (Exception ex) { vm.Perf.LiveStatus = L.T("Não foi possível ler os contadores de desempenho: ") + ex.Message; }
    }

    void OnPerfSample(PerfSample s)
    {
        PerfBucket? closed;
        lock (perfLock) closed = perfAgg.Add(s);
        if (closed != null)
        {
            try { perfStore.Append(closed); } catch { }
            if (closed.Start.Date != s.Time.Date) try { perfStore.Cleanup(s.Time); } catch { }
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible) return; // na bandeja: só grava, não redesenha
            vm.Perf.ShowLive(s);
            if (closed != null) LoadPerfHistory();
        });
    }

    void LoadPerfHistory()
    {
        var now = DateTime.Now;
        var list = perfStore.Load(now - vm.Perf.PeriodSpan, now);
        lock (perfLock)
            if (perfAgg.Current is { Samples: > 0 } cur) list.Add(cur); // bloco em andamento
        vm.Perf.SetHistory(list);
    }

    void FlushPerformance()
    {
        sampler?.Dispose();
        sampler = null;
        PerfBucket? last;
        lock (perfLock) last = perfAgg.Flush();
        if (last != null) try { perfStore.Append(last); } catch { }
    }

    void OpenPerfFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(perfStore.Folder) { UseShellExecute = true }); } catch { }
    }

    // ------------------------------------------------------------ atualização

    UpdateInfo? pendingUpdate;

    async Task CheckUpdatesAsync(bool silent)
    {
        if (vm.Updating) return;
        vm.Updating = true;
        try
        {
            if (!silent) vm.Status = L.T("Procurando atualizações...");
            var (info, message) = await Updater.CheckAsync();
            pendingUpdate = info;
            settings.LastUpdateCheck = DateTime.Now;
            settings.Save();
            if (pendingUpdate != null)
            {
                vm.UpdateText = L.T("Nova versão do Diagnosis MFR disponível: {0} (você está na v{1}).", pendingUpdate.Tag, Updater.Current);
                vm.UpdateAvailable = true;
                if (silent && !IsVisible)
                    Notify("Diagnosis MFR", L.T("Versão {0} disponível. Abra o app para atualizar.", pendingUpdate.Tag), Forms.ToolTipIcon.Info);
                if (!silent) vm.Status = message;
            }
            else if (!silent)
            {
                vm.UpdateAvailable = false;
                vm.Status = message;
                MessageBox.Show(this, message, L.T("Diagnosis MFR: atualizações"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                vm.Status = L.T("Não foi possível procurar atualizações: ") + ex.Message;
                MessageBox.Show(this, L.T("Não foi possível procurar atualizações (sem internet ou GitHub fora do ar):\n\n") + ex.Message,
                    L.T("Diagnosis MFR: atualizações"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally { vm.Updating = false; }
    }

    async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckUpdatesAsync(silent: false);

    async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (pendingUpdate == null) return;
        vm.Updating = true;
        try
        {
            await Updater.InstallAsync(pendingUpdate, new Progress<string>(s => vm.Status = s));
            ExitApp(); // a versão nova já foi aberta e assume o lugar
        }
        catch (UnauthorizedAccessException)
        {
            vm.Status = L.T("Sem permissão para trocar o arquivo nesta pasta. Mova o app para uma pasta sua (ex.: Documentos) ou abra como administrador e tente de novo.");
        }
        catch (Exception ex)
        {
            vm.Status = L.T("A atualização falhou: ") + ex.Message;
            MessageBox.Show(this, L.T("A atualização falhou: ") + ex.Message, L.T("Diagnosis MFR: atualizações"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { vm.Updating = false; }
    }

    // ------------------------------------------------------------ bandeja

    void ShowFromTray()
    {
        Show();
        LoadPerfHistory();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Fechar a janela mantém o monitor rodando na bandeja (se estiver ligado).
        if (!reallyExit && vm.Monitor)
        {
            e.Cancel = true;
            Hide();
            Notify("Diagnosis MFR", L.T("Continuo monitorando na bandeja. Clique com o botão direito no ícone para sair."), Forms.ToolTipIcon.Info);
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        FlushPerformance();
        monitor?.Dispose();
        tray.Visible = false;
        tray.Dispose();
        base.OnClosed(e);
        Application.Current.Shutdown();
    }

    void ChangeLanguage(string code)
    {
        settings.Language = code;
        settings.Save();
        FlushPerformance();
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false }); }
        catch (Exception ex) { vm.Status = L.T("Não foi possível reiniciar: ") + ex.Message; return; }
        ExitApp();
    }

    public void ExitApp()
    {
        reallyExit = true;
        // Remove o ícone da bandeja já, para não ficar um ícone "fantasma" no relógio.
        monitor?.Dispose();
        monitor = null;
        tray.Visible = false;
        Close();
        Application.Current.Shutdown();
    }
}
