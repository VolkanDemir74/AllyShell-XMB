using System.Diagnostics;
using System.IO;
using System.Management;
using System.Threading;
using Microsoft.Win32;
using Windows.System;

namespace AllyShell.UI;

// ASUS delivers the two system keys independently of the XInput gamepad.
// Event mapping documented by Yng314 (see README, Credits and licensing).
internal sealed class ArmouryButtons(Action home, Action<string> log) : IDisposable
{
    internal const string WorkerArg = "--ally-system-buttons";
    private const string DispatcherName = "AsusOptimizationStartupTask";
    private static string Channel(Guid id) => $@"Local\AllyShell.Buttons.{id:N}";
    internal static readonly bool Supported = IsAlly();
    private Process? _worker;
    private readonly System.Windows.Threading.Dispatcher _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    private CancellationTokenSource? _listening;
    private EventWaitHandle? _stop, _redirected;
    private long _right = -1000, _left = -1000;

    private static bool IsAlly()
    {
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            var model = $"{bios?.GetValue("SystemProductName")} {bios?.GetValue("BaseBoardProduct")}";
            return model.Contains("RC71L", StringComparison.OrdinalIgnoreCase) ||
                   model.Contains("RC72LA", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    internal void Enable(bool enabled)
    {
        if (!Supported) return;
        if (!enabled) { Dispose(); return; }
        if (_listening != null) return;
        _listening = new CancellationTokenSource();
        _ = ListenAsync(_listening.Token);
    }

    // Keep HOME in the shell. Failure to take over the OEM shortcuts must
    // never tear down the independent WMI subscription.
    private async Task ListenAsync(CancellationToken token)
    {
        var delay = 2;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var watcher = new ManagementEventWatcher(new ManagementScope(@"root\wmi"),
                    new EventQuery("SELECT * FROM AsusAtkWmiEvent"));
                var stopped = new TaskCompletionSource<ManagementStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
                watcher.Stopped += (_, e) => stopped.TrySetResult(e.Status);
                watcher.EventArrived += (_, e) =>
                {
                    if (token.IsCancellationRequested || stopped.Task.IsCompleted) return;
                    try
                    {
                        var id = Convert.ToInt32(e.NewEvent["EventID"]);
                        if (id is 56 or 147 or 166)
                            _dispatcher.InvokeAsync(() =>
                            {
                                if (!token.IsCancellationRequested && !stopped.Task.IsCompleted) OnButton(id);
                            });
                    }
                    catch (Exception ex) { log($"ASUS event: {ex.Message}"); }
                };
                await Task.Run(watcher.Start, token);
                try
                {
                    if (token.IsCancellationRequested) return;
                    if (!stopped.Task.IsCompleted) StartWorker();
                    var status = await stopped.Task.WaitAsync(token);
                    log($"ASUS WMI subscription stopped ({status}). Retrying.");
                }
                finally { watcher.Stop(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { log($"ASUS WMI: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}"); }
            if (token.IsCancellationRequested) return;
            StopWorker();
            try { await Task.Delay(TimeSpan.FromSeconds(delay), token); }
            catch (OperationCanceledException) { return; }
            delay = Math.Min(delay * 2, 60);
        }
    }

    private void OnButton(int id)
    {
        var now = Environment.TickCount64;
        if (id == 166)
        {
            if (now - _left < 600 || _redirected?.WaitOne(0) != true) return;
            _left = now;
            _ = ToggleCommandCenterAsync(_redirected);
            return;
        }
        if (now - _right < 600) return;
        _right = now;
        home();
    }

    private async Task ToggleCommandCenterAsync(EventWaitHandle redirected)
    {
        try
        {
            // ShellExecute offers the Store when the Game Bar protocol is missing.
            var uri = new Uri("ms-gamebar://toggleForeground");
            var support = await Launcher.QueryUriSupportAsync(uri, LaunchQuerySupportType.Uri);
            if (support != LaunchQuerySupportStatus.Available ||
                _redirected != redirected || !redirected.WaitOne(0)) return;
            using var commandCenter = Process.Start(new ProcessStartInfo(uri.OriginalString) { UseShellExecute = true });
        }
        catch (Exception ex) { log($"ASUS Command Center: {ex.Message}"); }
    }

    private void StartWorker()
    {
        try
        {
            var id = Guid.NewGuid();
            _stop = new(false, EventResetMode.ManualReset, Channel(id) + ".Stop");
            _redirected = new(false, EventResetMode.ManualReset, Channel(id) + ".Redirected");
            _worker = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { WorkerArg, Environment.ProcessId.ToString(), id.ToString("N") }
            }) ?? throw new IOException("Button handler did not start.");
            _worker.Exited += (sender, _) => _dispatcher.InvokeAsync(() =>
            {
                if (_worker == null || sender != _worker) return;
                log($"ASUS shortcut helper exited ({_worker.ExitCode}). HOME listener still active.");
                StopWorker();
            });
            _worker.EnableRaisingEvents = true;
        }
        catch (Exception ex) { StopWorker(); log($"ASUS shortcut helper: {ex.Message}"); }
    }

    public void Dispose()
    {
        _listening?.Cancel();
        _listening?.Dispose();
        _listening = null;
        StopWorker();
    }

    private void StopWorker()
    {
        var worker = _worker;
        _worker = null;
        _stop?.Set();
        _redirected?.Dispose();
        _redirected = null;
        _stop?.Dispose();
        _stop = null;
        if (worker == null) return;
        using (worker) worker.WaitForExit(2500);
    }

    // Restoration stays out of process so a shell crash does not strand ASUS keys.
    internal static int Run(string[] args)
    {
        if (!Supported || args is not [WorkerArg, var pidText, var key] ||
            !int.TryParse(pidText, out var pid) || !Guid.TryParseExact(key, "N", out var id)) return 1;
        try
        {
            using var parent = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            if (parent.SessionId != self.SessionId || parent.Id == self.Id ||
                !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 2;
            using var stop = EventWaitHandle.OpenExisting(Channel(id) + ".Stop");
            using var redirected = EventWaitHandle.OpenExisting(Channel(id) + ".Redirected");
            using var owner = new Mutex(false, @"Local\AllyShell.ArmouryButtons");
            try
            {
                while (!owner.WaitOne(500))
                    if (stop.WaitOne(0) || parent.HasExited) return 0;
            }
            catch (AbandonedMutexException) { }
            try { return ManageDispatcher(parent, stop, redirected); }
            finally { owner.ReleaseMutex(); }
        }
        catch (Exception ex) { return ex.HResult; }
    }

    private static int ManageDispatcher(Process parent, EventWaitHandle stop, EventWaitHandle redirected)
    {
        var session = parent.SessionId;
        string? restore = null;
        try
        {
            while (!stop.WaitOne(0) && !parent.HasExited)
            {
                // Only the current session's OEM user task can conflict. Leave
                // ASUS services, drivers, startup configuration and other sessions alone.
                using var task = FindDispatcher(session);
                if (task != null)
                {
                    var path = task.MainModule?.FileName ?? throw new IOException();
                    if (!IsFactoryPath(path)) return 3;
                    task.Kill(entireProcessTree: false);
                    restore = path;
                    if (!task.WaitForExit(1000)) return 4;
                    redirected.Set();
                }
                if (stop.WaitOne(2000)) break;
            }
            return 0;
        }
        finally
        {
            redirected.Reset();
            if (restore != null)
            {
                using var current = FindDispatcher(session);
                if (current == null && File.Exists(restore))
                {
                    using var restarted = Process.Start(new ProcessStartInfo(restore)
                    {
                        UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(restore)!
                    });
                }
            }
        }
    }

    private static bool IsFactoryPath(string path)
    {
        var root = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
        var parts = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar);
        return parts.Length == 3 && parts[0].StartsWith("asussci", StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("ASUSOptimization", StringComparison.OrdinalIgnoreCase) &&
            parts[2].Equals(DispatcherName + ".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static Process? FindDispatcher(int session)
    {
        Process? found = null;
        foreach (var process in Process.GetProcessesByName(DispatcherName))
        {
            try
            {
                if (found == null && process.SessionId == session && !process.HasExited)
                {
                    found = process;
                    continue;
                }
            }
            catch (InvalidOperationException) { }
            process.Dispose();
        }
        return found;
    }
}
