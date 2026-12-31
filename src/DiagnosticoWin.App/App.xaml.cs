using DiagnosticoWin.Core.Localization;
using System;
using System.Linq;
using System.Windows;

namespace DiagnosticoWin.App;

public partial class App : Application
{
    SingleInstance? instance;
    MainWindow? win;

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
        bool startHidden = e.Args.Contains("--bandeja", StringComparer.OrdinalIgnoreCase);
        // O início automático não fecha uma janela que o usuário já abriu.
        if (startHidden && SingleInstance.HasOlder()) { Shutdown(); return; }

        instance = new SingleInstance();
        var result = instance.CloseOlder();
        if (result == SingleInstance.Result.Blocked)
            MessageBox.Show(L.T("O Diagnosis MFR já está aberto como administrador. Feche-o pelo ícone da bandeja (botão direito, Sair) e abra de novo."),
                "Diagnosis MFR", MessageBoxButton.OK, MessageBoxImage.Information);
        if (result != SingleInstance.Result.Ok) { Shutdown(); return; }
        instance.OnSuperseded(() => Dispatcher.BeginInvoke(() => { if (win != null) win.ExitApp(); else Shutdown(); }));

        Settings.MigrateRunKey();
        win = new MainWindow(startHidden);
        if (!startHidden) win.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
