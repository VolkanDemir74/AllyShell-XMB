using System.Diagnostics;
using AllyShell.Core.Data;
using AllyShell.Core.Library;
namespace AllyShell.Core.Launching;

public enum GameSessionState { Idle, Launching, Running, Returning, Failed }
public sealed class PlaytimeRecord { public string EntryId { get; set; }=""; public long TotalSeconds { get; set; } public DateTimeOffset? LastPlayed { get; set; } public int SessionCount { get; set; } }

public sealed class GameSessionService
{
    public GameSessionState State { get; private set; }
    private List<Process>? _tracked;
    public bool TracksProcess(int id) =>
        State == GameSessionState.Running && _tracked?.Any(p => p.Id == id && IsAlive(p)) == true;
    private static bool IsAlive(Process process)
    {
        try { return !process.HasExited; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
    public event Action<GameSessionState>? StateChanged;
    public TimeSpan LaunchTimeout { get; set; }=TimeSpan.FromSeconds(60);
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
    public async Task<bool> LaunchAndTrackAsync(LibraryEntry entry,CancellationToken token)
    {
        if(State is not GameSessionState.Idle and not GameSessionState.Failed)return false;
        SetState(GameSessionState.Launching);
        var started = DateTimeOffset.Now;
        var tracked = new List<Process>();
        try
        {
            token.ThrowIfCancellationRequested();
            var before = new HashSet<int>();
            foreach (var process in Process.GetProcesses())
                using (process) before.Add(process.Id);
            var direct = Process.Start(new ProcessStartInfo(entry.Target){Arguments=entry.Arguments??"",WorkingDirectory=entry.WorkingDirectory??"",UseShellExecute=true});
            // Direct EXEs imported from JSON need no work folder or process mapping.
            // A protocol handler (e.g. Steam) is not itself the game.
            if (direct != null && string.IsNullOrWhiteSpace(entry.ProcessName) &&
                entry.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !before.Contains(direct.Id) && IsAlive(direct))
                tracked.Add(direct);
            else direct?.Dispose();

            var deadline = DateTime.UtcNow + LaunchTimeout;
            while (tracked.Count == 0 && DateTime.UtcNow < deadline)
            {
                token.ThrowIfCancellationRequested();
                FindMatchingProcesses(entry, before, tracked);
                if (tracked.Count == 0) await Task.Delay(350, token);
            }
            if(tracked.Count==0){SetState(GameSessionState.Failed);return false;}
            _tracked = tracked;
            SetState(GameSessionState.Running); await SaveSessionStartedAsync(entry.Id);
            while(!token.IsCancellationRequested)
            {
                await Task.Delay(750,token);
                tracked.RemoveAll(p => { if (IsAlive(p)) return false; p.Dispose(); return true; });
                FindMatchingProcesses(entry, before, tracked);
                if(tracked.Count==0)break;
            }
            SetState(GameSessionState.Returning);await SaveElapsedAsync(entry.Id,DateTimeOffset.Now-started);SetState(GameSessionState.Idle);return true;
        }
        catch(OperationCanceledException){SetState(GameSessionState.Returning);SetState(GameSessionState.Idle);return false;}
        catch{SetState(GameSessionState.Failed);return false;}
        finally { _tracked = null; foreach (var process in tracked) process.Dispose(); }
    }
    private static void FindMatchingProcesses(LibraryEntry entry, HashSet<int> before, List<Process> tracked)
    {
        var name = Path.GetFileNameWithoutExtension(entry.ProcessName);
        var folder = !string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(entry.WorkingDirectory) ? null :
            Path.TrimEndingDirectorySeparator(entry.WorkingDirectory) + Path.DirectorySeparatorChar;
        if (string.IsNullOrWhiteSpace(name) && folder == null) return;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (!before.Contains(process.Id) && tracked.All(p => p.Id != process.Id) &&
                    ((!string.IsNullOrWhiteSpace(name) && process.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
                     (folder != null && process.MainModule?.FileName?.StartsWith(folder, StringComparison.OrdinalIgnoreCase) == true)))
                {
                    tracked.Add(process);
                    continue;
                }
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            process.Dispose();
        }
    }
    private static async Task SaveSessionStartedAsync(string id){var records=await AtomicJsonStore.LoadAsync(AllyShellPaths.PlaytimeFile,()=>new List<PlaytimeRecord>());var record=records.FirstOrDefault(x=>x.EntryId==id);if(record is null){record=new(){EntryId=id};records.Add(record);}record.LastPlayed=DateTimeOffset.Now;record.SessionCount++;await AtomicJsonStore.SaveAsync(AllyShellPaths.PlaytimeFile,records);}
    private static async Task SaveElapsedAsync(string id,TimeSpan elapsed){var records=await AtomicJsonStore.LoadAsync(AllyShellPaths.PlaytimeFile,()=>new List<PlaytimeRecord>());var record=records.FirstOrDefault(x=>x.EntryId==id);if(record is null){record=new(){EntryId=id};records.Add(record);}record.TotalSeconds+=Math.Max(0,(long)elapsed.TotalSeconds);await AtomicJsonStore.SaveAsync(AllyShellPaths.PlaytimeFile,records);}
    private void SetState(GameSessionState state){State=state;StateChanged?.Invoke(state);}
}
