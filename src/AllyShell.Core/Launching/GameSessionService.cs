using System.Diagnostics;
using System.Runtime.InteropServices;
using AllyShell.Core.Data;
using AllyShell.Core.Library;
namespace AllyShell.Core.Launching;

public enum GameSessionState { Idle, Launching, Running, Returning, Failed }
public sealed class PlaytimeRecord { public string EntryId { get; set; }=""; public long TotalSeconds { get; set; } public DateTimeOffset? LastPlayed { get; set; } public int SessionCount { get; set; } }

public sealed class GameSessionService
{
    public GameSessionState State { get; private set; }
    private List<Process>? _tracked;
    private GameTarget? _target;
    private GameTarget? _previousTarget;

    public bool MatchesPreviousGame(int pid)
    {
        if (_previousTarget == null || _target != null || pid == Environment.ProcessId) return false;
        using var match = MatchWindowProcess(pid, _previousTarget);
        return match != null;
    }
    public bool TracksProcess(int id)
    {
        if (id == Environment.ProcessId || _tracked == null || _target == null ||
            State is not (GameSessionState.Launching or GameSessionState.Running)) return false;
        if (_tracked.Any(p => p.Id == id && IsAlive(p))) return true;
        // The first foreground event can beat the periodic scan. Bind the
        // actual game now, including a Steam window replacing a launcher.
        var process = MatchWindowProcess(id, _target);
        if (process == null) return false;
        _tracked.Add(process);
        return true;
    }

    private static Process? MatchWindowProcess(int id, GameTarget target)
    {
        try
        {
            var process = Process.GetProcessById(id);
            if (target.Matches(process, existing: true)) return process;
            process.Dispose();
        }
        catch (ArgumentException) { }
        return null;
    }

    // Enumerate in Z order, including minimized windows. Do not use the
    // Steam client PID, a localized caption or the launcher's original HWND.
    public nint FindGameWindow(bool forStartup = false)
    {
        if (_target == null || (forStartup && _tracked is not { Count: > 0 })) return 0;
        nint found = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindowThreadProcessId(hwnd, out var id) == 0) return true;
            // Startup polling only needs processes already identified by the session.
            // Skip helper windows that cannot receive foreground input.
            if (forStartup)
            {
                const int toolWindow = 0x80, noActivate = 0x08000000;
                if (_tracked?.Any(p => p.Id == id && IsAlive(p)) != true || !IsWindowEnabled(hwnd) ||
                    (GetWindowLong(hwnd, -20) & (toolWindow | noActivate)) != 0 ||
                    !GetClientRect(hwnd, out var bounds) || bounds.Right <= 0 || bounds.Bottom <= 0) return true;
            }
            else if (!TracksProcess(id)) return true;
            found = hwnd;
            return false;
        }, 0);
        return found;
    }

    private delegate bool WindowCallback(nint hwnd, nint data);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    private static bool IsAlive(Process process)
    {
        try { return !process.HasExited; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
    public event Action<GameSessionState>? StateChanged;
    public TimeSpan LaunchTimeout { get; set; } = TimeSpan.FromMinutes(2);
    public static async Task RecordProgramAsync(string id, TimeSpan elapsed)
    {
        var records = await AtomicJsonStore.LoadAsync(AllyShellPaths.PlaytimeFile, () => new List<PlaytimeRecord>());
        var record = records.FirstOrDefault(x => x.EntryId == id);
        if (record == null) records.Add(record = new PlaytimeRecord { EntryId = id });
        record.LastPlayed = DateTimeOffset.Now - elapsed;
        record.SessionCount++;
        record.TotalSeconds += Math.Max(0, (long)elapsed.TotalSeconds);
        await AtomicJsonStore.SaveAsync(AllyShellPaths.PlaytimeFile, records);
    }
    public async Task<bool> LaunchAndTrackAsync(LibraryEntry entry, CancellationToken token,
        Action<nint>? focusExisting = null, int? attachPid = null)
    {
        if(State is not GameSessionState.Idle and not GameSessionState.Failed)return false;
        SetState(GameSessionState.Launching);
        var started = DateTimeOffset.Now;
        var tracked = new List<Process>();
        try
        {
            token.ThrowIfCancellationRequested();
            _target = attachPid.HasValue && _previousTarget != null ? _previousTarget : new GameTarget(entry);
            _tracked = tracked;
            var before = new HashSet<int>();
            foreach (var process in Process.GetProcesses())
                using (process) before.Add(process.Id);
            var existing = attachPid.HasValue ? 0 : FindGameWindow();
            Process? direct = null;
            if (attachPid is int pid)
            {
                // A late HOME press may reconnect to the previous game, but
                // must never start a new copy if its window just disappeared.
                if (!TracksProcess(pid)) { SetState(GameSessionState.Failed); return false; }
            }
            else if (existing != 0)
            {
                focusExisting?.Invoke(existing);
            }
            else if (_target.FindStartingExecutable() is { } starting)
            {
                tracked.Add(starting);
            }
            else
            {
                direct = Process.Start(new ProcessStartInfo(entry.Target)
                {
                    Arguments = entry.Arguments ?? "", WorkingDirectory = entry.WorkingDirectory ?? "", UseShellExecute = true
                });
            }
            // Direct EXEs imported from JSON need no work folder or process mapping.
            // A protocol handler (e.g. Steam) is not itself the game.
            if (direct != null && string.IsNullOrWhiteSpace(entry.ProcessName) &&
                entry.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !before.Contains(direct.Id) && IsAlive(direct))
                tracked.Add(direct);
            else direct?.Dispose();

            var deadline = Environment.TickCount64 + (long)LaunchTimeout.TotalMilliseconds;
            while (tracked.Count == 0 && Environment.TickCount64 < deadline)
            {
                token.ThrowIfCancellationRequested();
                FindMatchingProcesses(_target, before, tracked);
                if (tracked.Count == 0) await Task.Delay(350, token);
            }
            if(tracked.Count==0){SetState(GameSessionState.Failed);return false;}
            SetState(GameSessionState.Running);
            try { await SaveSessionStartedAsync(entry.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
            long missingSince = 0;
            var gameWindowSeen = attachPid.HasValue || existing != 0;
            long firstWindowAt = 0;
            while(!token.IsCancellationRequested)
            {
                await Task.Delay(750,token);
                if (!gameWindowSeen && _target.Steam)
                {
                    // A short-lived Steam splash is not proof of a completed handoff.
                    if (!tracked.Any(HasWindow)) firstWindowAt = 0;
                    else if (firstWindowAt == 0) firstWindowAt = Environment.TickCount64;
                    else gameWindowSeen = Environment.TickCount64 - firstWindowAt >= 3000;
                }
                tracked.RemoveAll(p => { if (IsAlive(p)) return false; p.Dispose(); return true; });
                FindMatchingProcesses(_target, before, tracked);
                if (tracked.Count != 0) { missingSince = 0; continue; }
                if (!_target.Steam) break;
                if (FindGameWindow() != 0) { missingSince = 0; continue; }
                if (!gameWindowSeen && Environment.TickCount64 < deadline) continue;
                // Allow a short gap between a Steam bootstrapper and the game.
                if (missingSince == 0) missingSince = Environment.TickCount64;
                if (Environment.TickCount64 - missingSince >= 1500) break;
            }
            SetState(GameSessionState.Returning);await SaveElapsedAsync(entry.Id,DateTimeOffset.Now-started);SetState(GameSessionState.Idle);return true;
        }
        catch(OperationCanceledException){SetState(GameSessionState.Returning);SetState(GameSessionState.Idle);return false;}
        catch{SetState(GameSessionState.Failed);return false;}
        finally
        {
            _previousTarget = _target;
            _tracked = null;
            _target = null;
            foreach (var process in tracked) process.Dispose();
        }
    }
    private static bool HasWindow(Process process)
    {
        try { process.Refresh(); return process.MainWindowHandle != 0; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
    private static void FindMatchingProcesses(GameTarget target, HashSet<int> before, List<Process> tracked)
    {
        foreach (var process in Process.GetProcesses())
        {
            if (!before.Contains(process.Id) && tracked.All(p => p.Id != process.Id) && target.Matches(process))
            {
                tracked.Add(process);
                continue;
            }
            process.Dispose();
        }
    }
    private static async Task SaveSessionStartedAsync(string id){var records=await AtomicJsonStore.LoadAsync(AllyShellPaths.PlaytimeFile,()=>new List<PlaytimeRecord>());var record=records.FirstOrDefault(x=>x.EntryId==id);if(record is null){record=new(){EntryId=id};records.Add(record);}record.LastPlayed=DateTimeOffset.Now;record.SessionCount++;await AtomicJsonStore.SaveAsync(AllyShellPaths.PlaytimeFile,records);}
    private static async Task SaveElapsedAsync(string id,TimeSpan elapsed){var records=await AtomicJsonStore.LoadAsync(AllyShellPaths.PlaytimeFile,()=>new List<PlaytimeRecord>());var record=records.FirstOrDefault(x=>x.EntryId==id);if(record is null){record=new(){EntryId=id};records.Add(record);}record.TotalSeconds+=Math.Max(0,(long)elapsed.TotalSeconds);await AtomicJsonStore.SaveAsync(AllyShellPaths.PlaytimeFile,records);}
    private void SetState(GameSessionState state){State=state;StateChanged?.Invoke(state);}
}
