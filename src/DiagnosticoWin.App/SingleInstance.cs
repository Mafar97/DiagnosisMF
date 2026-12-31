using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;

namespace DiagnosticoWin.App;

/// <summary>
/// Uma cópia só por vez: a mais nova fecha todas as mais antigas. Cada cópia escuta um evento próprio (pelo PID),
/// então nenhum aviso se perde quando o app é aberto várias vezes seguidas.
/// </summary>
sealed class SingleInstance : IDisposable
{
    public enum Result { Ok, Superseded, Blocked }

    // Até a 0.9.0 todas as cópias dividiam este evento, que acorda só uma por aviso.
    const string LegacyQuitEvent = @"Local\DiagnosticoWin.Fechar";
    static readonly TimeSpan AskTimeout = TimeSpan.FromSeconds(8);
    static readonly TimeSpan SelfExitTimeout = TimeSpan.FromSeconds(4);
    // Inclui o nome antigo e cópias baixadas de novo, como "DiagnosisMF (1)". Não inclui o diagnosismf-cli.
    static readonly Regex AppName = new(@"^(DiagnosisMF|DiagnosticoWin)( ?\(\d+\))?$", RegexOptions.IgnoreCase);

    readonly EventWaitHandle quit;
    RegisteredWaitHandle? wait;

    public SingleInstance() => quit = CreateQuitEvent();

    static string EventName(int pid) => @"Local\DiagnosisMFR.Fechar." + pid;

    static EventWaitHandle CreateQuitEvent()
    {
        // Permissão explícita para o usuário: sem ela, uma cópia comum não consegue avisar outra aberta como administrador.
        var security = new EventWaitHandleSecurity();
        using var id = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new EventWaitHandleAccessRule(id.User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        return EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, EventName(Environment.ProcessId), out _, security);
    }

    public static bool HasOlder()
    {
        var older = Older();
        older.ForEach(p => p.Dispose());
        return older.Count > 0;
    }

    /// <summary>Fecha as cópias mais antigas e espera elas saírem.</summary>
    public Result CloseOlder()
    {
        var older = Older();
        try
        {
            var clock = Stopwatch.StartNew();
            while (older.Any(p => !Exited(p)) && clock.Elapsed < AskTimeout)
            {
                // Repete o aviso: a outra cópia pode ainda não ter criado o evento, e o evento antigo acorda uma de cada vez.
                foreach (var p in older) if (!Exited(p)) Signal(EventName(p.Id));
                Signal(LegacyQuitEvent);
                if (quit.WaitOne(100)) return Result.Superseded; // abriram outra depois desta
            }
            foreach (var p in older)
                if (!Exited(p))
                    try { p.Kill(); p.WaitForExit(2000); } catch { } // travada; se for de administrador, o Windows recusa
            return older.All(Exited) ? Result.Ok : Result.Blocked;
        }
        finally { older.ForEach(p => p.Dispose()); }
    }

    /// <summary>Chama <paramref name="close"/> quando uma cópia mais nova abrir. Se o app não sair a tempo, encerra à força.</summary>
    public void OnSuperseded(Action close) =>
        wait = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) =>
        {
            close();
            Thread.Sleep(SelfExitTimeout); // ex.: uma caixa de mensagem aberta segura o fechamento
            Environment.Exit(0);
        }, null, Timeout.Infinite, true);

    static List<Process> Older()
    {
        using var me = Process.GetCurrentProcess();
        var myStart = me.StartTime;
        var list = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            if (p.Id != me.Id && AppName.IsMatch(p.ProcessName) && SameSession(p, me) && IsOlder(p, myStart, me.Id)) list.Add(p);
            else p.Dispose();
        }
        return list;
    }

    static bool SameSession(Process p, Process me)
    {
        try { return p.SessionId == me.SessionId; } catch { return false; }
    }

    static bool IsOlder(Process p, DateTime myStart, int myId)
    {
        try
        {
            int c = p.StartTime.CompareTo(myStart);
            return c < 0 || (c == 0 && p.Id < myId);
        }
        catch (InvalidOperationException) { return false; } // já saiu
        catch { return true; }
    }

    static bool Exited(Process p)
    {
        try { return p.HasExited; }
        catch (InvalidOperationException) { return true; }
        catch { return false; }
    }

    static void Signal(string name)
    {
        try
        {
            if (!EventWaitHandleAcl.TryOpenExisting(name, EventWaitHandleRights.Modify, out var e)) return;
            using (e) e.Set();
        }
        catch { } // sem permissão: cópia antiga aberta como administrador
    }

    public void Dispose()
    {
        wait?.Unregister(null);
        quit.Dispose();
    }
}
