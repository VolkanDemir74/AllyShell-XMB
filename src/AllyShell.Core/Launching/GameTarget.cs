using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AllyShell.Core.Library;
using Microsoft.Win32.SafeHandles;

namespace AllyShell.Core.Launching;

// A Steam URI identifies an installation. Steam itself is never the HOME target.
internal sealed class GameTarget
{
    private readonly string? _name, _exe, _directory;
    private readonly int _session;
    internal bool Steam { get; }

    internal GameTarget(LibraryEntry entry)
    {
        using var current = Process.GetCurrentProcess();
        _session = current.SessionId;
        var id = SteamGameDiscovery.LinkedAppId(entry);
        Steam = id != null;
        var folder = entry.WorkingDirectory;
        if (Steam)
        {
            var game = SteamGameDiscovery.Discover().FirstOrDefault(g => g.AppId == id);
            folder = game?.InstallDirectory ?? folder;
        }
        if (!string.IsNullOrWhiteSpace(entry.ProcessName))
            _name = Path.GetFileNameWithoutExtension(entry.ProcessName);
        if (!string.IsNullOrWhiteSpace(folder))
            _directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder))) + Path.DirectorySeparatorChar;
        var target = Environment.ExpandEnvironmentVariables(entry.Target.Trim().Trim('"'));
        if (!Steam && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            if (Path.IsPathFullyQualified(target)) _exe = Path.GetFullPath(target);
            else if (_directory != null) _exe = Path.GetFullPath(target, _directory);
        }
    }

    internal bool Matches(Process process, bool existing = false)
    {
        try
        {
            if (process.Id == Environment.ProcessId || process.SessionId != _session || process.HasExited) return false;
            if (_name != null && !process.ProcessName.Equals(_name, StringComparison.OrdinalIgnoreCase)) return false;
            if (_name != null && !Steam) return true;
            if (_directory == null && _exe == null) return false;
            // Only request limited query access. Reading MainModule can fail
            // for games even when Windows will give us the image path.
            using var handle = OpenProcess(0x1000, false, process.Id);
            if (handle.IsInvalid) return false;
            var path = new StringBuilder(1024);
            var size = path.Capacity;
            if (!QueryFullProcessImageName(handle, 0, path, ref size)) return false;
            var image = path.ToString();
            if (_exe != null && image.Equals(_exe, StringComparison.OrdinalIgnoreCase)) return true;
            // Never adopt an unrelated pre-existing EXE just for sharing a working directory.
            return (Steam || !existing) && _directory != null &&
                image.StartsWith(_directory, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    // A direct EXE can be running before it creates a top-level window.
    // Avoid relaunching it without claiming a launcher or a shared folder.
    internal Process? FindStartingExecutable()
    {
        if (_exe == null || _name != null) return null;
        Process? match = null;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(_exe)))
        {
            if (match == null && Matches(process, existing: true)) match = process;
            else process.Dispose();
        }
        return match;
    }

    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int size);
}
