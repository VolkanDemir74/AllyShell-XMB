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
        State == GameSessionState.Running && _tracked?.Any(p => p.Id == id && !p.HasExited) == true;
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
        SetState(GameSessionState.Launching);var before=Process.GetProcesses().Select(p=>p.Id).ToHashSet();var started=DateTimeOffset.Now;
        try
        {
            Process.Start(new ProcessStartInfo(entry.Target){Arguments=entry.Arguments??"",WorkingDirectory=entry.WorkingDirectory??"",UseShellExecute=true});
            var tracked=await WaitForGameProcessesAsync(entry,before,token);
            if(tracked.Count==0){SetState(GameSessionState.Failed);return false;}
            _tracked = tracked;
            SetState(GameSessionState.Running); await SaveSessionStartedAsync(entry.Id);
            while(!token.IsCancellationRequested)
            {
                await Task.Delay(1000,token);tracked.RemoveAll(p=>{try{return p.HasExited;}catch{return true;}});
                foreach(var process in FindMatchingProcesses(entry,before))if(tracked.All(p=>p.Id!=process.Id))tracked.Add(process);
                if(tracked.Count==0)break;
            }
            SetState(GameSessionState.Returning);await SaveElapsedAsync(entry.Id,DateTimeOffset.Now-started);SetState(GameSessionState.Idle);return true;
        }
        catch(OperationCanceledException){SetState(GameSessionState.Returning);SetState(GameSessionState.Idle);return false;}
        catch{SetState(GameSessionState.Failed);return false;}
        finally { _tracked = null; }
    }
    private async Task<List<Process>> WaitForGameProcessesAsync(LibraryEntry entry,HashSet<int> before,CancellationToken token)
    {
        var deadline=DateTime.UtcNow+LaunchTimeout;while(DateTime.UtcNow<deadline&&!token.IsCancellationRequested){var found=FindMatchingProcesses(entry,before);if(found.Count>0)return found;await Task.Delay(500,token);}return [];
    }
    private static List<Process> FindMatchingProcesses(LibraryEntry entry,HashSet<int> before)
    {
        var result=new List<Process>();foreach(var p in Process.GetProcesses()){try{if(before.Contains(p.Id))continue;if(!string.IsNullOrWhiteSpace(entry.ProcessName)&&p.ProcessName.Equals(Path.GetFileNameWithoutExtension(entry.ProcessName),StringComparison.OrdinalIgnoreCase)){result.Add(p);continue;}var path=p.MainModule?.FileName;if(!string.IsNullOrWhiteSpace(path)&&!string.IsNullOrWhiteSpace(entry.WorkingDirectory)&&path.StartsWith(entry.WorkingDirectory,StringComparison.OrdinalIgnoreCase))result.Add(p);}catch{}}return result;
    }
    private static async Task SaveSessionStartedAsync(string id){var records=await AtomicJsonStore.LoadAsync(AllyShellPaths.PlaytimeFile,()=>new List<PlaytimeRecord>());var record=records.FirstOrDefault(x=>x.EntryId==id);if(record is null){record=new(){EntryId=id};records.Add(record);}record.LastPlayed=DateTimeOffset.Now;record.SessionCount++;await AtomicJsonStore.SaveAsync(AllyShellPaths.PlaytimeFile,records);}
    private static async Task SaveElapsedAsync(string id,TimeSpan elapsed){var records=await AtomicJsonStore.LoadAsync(AllyShellPaths.PlaytimeFile,()=>new List<PlaytimeRecord>());var record=records.FirstOrDefault(x=>x.EntryId==id);if(record is null){record=new(){EntryId=id};records.Add(record);}record.TotalSeconds+=Math.Max(0,(long)elapsed.TotalSeconds);await AtomicJsonStore.SaveAsync(AllyShellPaths.PlaytimeFile,records);}
    private void SetState(GameSessionState state){State=state;StateChanged?.Invoke(state);}
}
