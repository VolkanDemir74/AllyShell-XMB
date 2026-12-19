using System.Diagnostics;
using System.IO;
using System.Management;
using System.Threading;
using Microsoft.Win32;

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
    private EventWaitHandle? _stop, _press;
    private RegisteredWaitHandle? _listener;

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
        if (_worker is { HasExited: false }) return;
        Dispose();
        try
        {
            var id = Guid.NewGuid();
            _stop = new(false, EventResetMode.ManualReset, Channel(id) + ".Stop");
            _press = new(false, EventResetMode.AutoReset, Channel(id) + ".Home");
            var signal = _press;
            _listener = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
            {
                if (signal == _press) home();
            }, null, Timeout.Infinite, false);
            _worker = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { WorkerArg, Environment.ProcessId.ToString(), id.ToString("N") }
            }) ?? throw new IOException("Button handler did not start.");
            _worker.Exited += (sender, _) =>
            {
                if (sender == _worker) log("ASUS button handler stopped. Check ASUS System Control Interface.");
            };
            _worker.EnableRaisingEvents = true;
        }
        catch (Exception ex) { Dispose(); log($"ASUS buttons: {ex.Message}"); }
    }

    public void Dispose()
    {
        var worker = _worker;
        _worker = null;
        _listener?.Unregister(null);
        _listener = null;
        _stop?.Set();
        _press?.Dispose();
        _press = null;
        _stop?.Dispose();
        _stop = null;
        if (worker == null) return;
        using (worker) worker.WaitForExit(2500);
    }

    // The worker owns both the subscription and restoration. It also observes
    // the original process handle so a shell crash does not strand ASUS keys.
    internal static void Run(string[] args)
    {
        if (!Supported || args is not [WorkerArg, var pidText, var key] ||
            !int.TryParse(pidText, out var pid) || !Guid.TryParseExact(key, "N", out var id)) return;
        try
        {
            using var parent = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            if (parent.SessionId != self.SessionId || parent.Id == self.Id ||
                !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;
            using var stop = EventWaitHandle.OpenExisting(Channel(id) + ".Stop");
            using var press = EventWaitHandle.OpenExisting(Channel(id) + ".Home");
            using var owner = new Mutex(false, @"Local\AllyShell.ArmouryButtons");
            try { if (!owner.WaitOne(3000)) return; }
            catch (AbandonedMutexException) { }
            try { Listen(parent, stop, press); }
            finally { owner.ReleaseMutex(); }
        }
        catch (Exception ex) { Trace.WriteLine(ex); Environment.ExitCode = 1; }
    }

    private static void Listen(Process parent, EventWaitHandle stop, EventWaitHandle press)
    {
        var session = parent.SessionId;
        using var watcher = new ManagementEventWatcher(new ManagementScope(@"\\.\root\wmi"),
            new WqlEventQuery("SELECT * FROM AsusAtkWmiEvent"));
        var gate = new object();
        long right = -1000, left = -1000;
        bool active = false;
        string? restore = null;
        watcher.EventArrived += (_, e) =>
        {
            lock (gate)
            {
                if (!active) return;
                try
                {
                    var now = Environment.TickCount64;
                    switch (Convert.ToInt32(e.NewEvent["EventID"]))
                    {
                        case 56 or 147 when now - right >= 600:
                            right = now;
                            press.Set();
                            break;
                        case 166 when restore != null && now - left >= 600:
                            left = now;
                            using (Process.Start(new ProcessStartInfo("ms-gamebar://toggleForeground") { UseShellExecute = true })) { }
                            break;
                    }
                }
                catch (Exception ex) { Trace.WriteLine(ex); }
            }
        };
        watcher.Stopped += (_, _) =>
        {
            try { stop.Set(); }
            catch (ObjectDisposedException) { }
        };
        watcher.Start();
        try
        {
            while (!stop.WaitOne(0) && !parent.HasExited)
            {
                // Only the current session's OEM user task can conflict. Leave
                // ASUS services, drivers, startup configuration and other sessions alone.
                lock (gate)
                {
                    using var task = FindDispatcher(session);
                    if (task != null)
                    {
                        var path = task.MainModule?.FileName ?? throw new IOException();
                        if (!IsFactoryPath(path)) return;
                        task.Kill(entireProcessTree: false);
                        restore = path;
                        if (!task.WaitForExit(1000)) return;
                    }
                    active = true;
                }
                if (stop.WaitOne(2000)) break;
            }
        }
        finally
        {
            lock (gate) active = false;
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
