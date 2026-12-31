using DiagnosticoWin.Core.Localization;
using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace DiagnosticoWin.App;

public partial class App : Application
{
    // Instância única: ao abrir de novo, a instância anterior é avisada para fechar e esta assume.
    const string MutexName = @"Local\DiagnosticoWin.Instancia";
    const string QuitEventName = @"Local\DiagnosticoWin.Fechar";
    Mutex? mutex;
    EventWaitHandle? quitEvent;
    RegisteredWaitHandle? quitWait;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, a) =>
        {
            MessageBox.Show(L.T("Erro inesperado no Diagnosis MFR:\n\n") + a.Exception.Message, "Diagnosis MFR",
                MessageBoxButton.OK, MessageBoxImage.Error);
            a.Handled = true;
        };

        L.Language = Settings.Load().Language;
        TakeOverPreviousInstance();
        Settings.MigrateRunKey();

        bool startHidden = e.Args.Contains("--bandeja", StringComparer.OrdinalIgnoreCase);
        var win = new MainWindow(startHidden);
        if (!startHidden) win.Show();

        // Quando uma nova instância abrir, ela sinaliza este evento e nós fechamos.
        quitWait = ThreadPool.RegisterWaitForSingleObject(quitEvent!, (_, _) =>
            Dispatcher.BeginInvoke(() => (MainWindow as MainWindow ?? win).ExitApp()), null, Timeout.Infinite, true);
    }

    void TakeOverPreviousInstance()
    {
        quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        mutex = new Mutex(false, MutexName);
        bool owned;
        try { owned = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { owned = true; }

        if (!owned)
        {
            quitEvent.Set();                       // pede para a anterior fechar
            try { owned = mutex.WaitOne(TimeSpan.FromSeconds(8)); }
            catch (AbandonedMutexException) { owned = true; }
            quitEvent.Reset();
            // Se a anterior não fechar (ex.: rodando como administrador), seguimos assim mesmo.
        }
        if (!owned) { mutex.Dispose(); mutex = null; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        quitWait?.Unregister(null);
        try { mutex?.ReleaseMutex(); } catch { }
        mutex?.Dispose();
        quitEvent?.Dispose();
        base.OnExit(e);
    }
}
