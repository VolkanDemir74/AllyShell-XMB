using System.Windows;
using Microsoft.Win32;

namespace AllyShell.UI;

public partial class App
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string StartupCommand => $"\"{Environment.ProcessPath}\" --startup";
    private EventWaitHandle? _show;
    private RegisteredWaitHandle? _listener;

    internal static bool AutoStartEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return string.Equals(key?.GetValue("AllyShell") as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); return false; }
        }
    }

    internal static void SetAutoStart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue("AllyShell", StartupCommand);
        else if (AutoStartEnabled) key.DeleteValue("AllyShell", false);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.FirstOrDefault() == ArmouryButtons.WorkerArg)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = await Task.Run(() => ArmouryButtons.Run(e.Args));
            Shutdown(exitCode);
            return;
        }
        if (Updates.UpdateInstaller.HandleStartup(e.Args))
        {
            Shutdown();
            return;
        }
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\AllyShell.ShowWindow", out var first);
        if (!first)
        {
            if (!e.Args.Contains("--startup")) _show.Set();
            Shutdown();
            return;
        }
        var shell = new MainWindow();
        MainWindow = shell;
        SessionEnding += (_, _) => shell.AllowExit = true;
        shell.InitializeTray(e.Args.Contains("--tray"), e.Args is ["--updated", _, _]);
        _listener = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) =>
            Dispatcher.InvokeAsync(shell.ShowShell), null, Timeout.Infinite, false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        (MainWindow as MainWindow)?.StopArmouryButtons();
        _listener?.Unregister(null);
        _show?.Dispose();
        base.OnExit(e);
    }
}

