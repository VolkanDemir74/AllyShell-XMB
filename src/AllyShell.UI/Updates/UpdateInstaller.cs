using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Windows;

namespace AllyShell.UI.Updates;

internal static class UpdateInstaller
{
    private const string Executable = "AllyShell.UI.exe";
    private static string Work(Guid id) => Path.Combine(Path.GetTempPath(), $"AllyShell-update-{id:N}");
    private static string Ready(Guid id) => $@"Local\AllyShell.Update.{id:N}";

    internal static async Task StartAsync(ReleasePackage package, IProgress<long> progress,
        Func<Task<byte[]?>> captureTheme, CancellationToken token)
    {
        var id = Guid.NewGuid();
        var work = Directory.CreateDirectory(Work(id)).FullName;
        try
        {
            await GitHubUpdates.DownloadAsync(package, work, progress, token);
            var theme = await captureTheme();
            using var shared = MemoryMappedFile.CreateNew(Ready(id) + ".Theme", sizeof(int) + (theme?.Length ?? 0));
            using (var writer = new BinaryWriter(shared.CreateViewStream()))
            {
                writer.Write(theme?.Length ?? 0);
                if (theme != null) writer.Write(theme);
            }
            token.ThrowIfCancellationRequested();
            using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, Ready(id));
            var staged = Path.Combine(work, "app");
            using var helper = Process.Start(new ProcessStartInfo(Path.Combine(staged, Executable))
            {
                WorkingDirectory = staged, UseShellExecute = false,
                ArgumentList = { "--apply-update", id.ToString("N"), Environment.ProcessId.ToString() }
            }) ?? throw new IOException();
            // Keep this instance open until the new runtime has actually started.
            if (!await Task.Run(() => ready.WaitOne(TimeSpan.FromSeconds(20)))) throw new TimeoutException();
        }
        catch
        {
            Cleanup(id);
            throw;
        }
    }

    internal static bool HandleStartup(string[] args)
    {
        if (args is ["--updated", var key, var pid] && Guid.TryParseExact(key, "N", out var previous) && int.TryParse(pid, out var helperId))
        {
            _ = Task.Run(() =>
            {
                try
                {
                    using var helper = Process.GetProcessById(helperId);
                    if (!helper.WaitForExit(30000)) return;
                }
                catch (ArgumentException) { } // Already exited.
                Cleanup(previous);
            });
        }
        if (args is not ["--apply-update", var code, var parentId]) return false;
        if (!Guid.TryParseExact(code, "N", out var id) || !int.TryParse(parentId, out var processId)) return true;
        var source = Path.Combine(Work(id), "app");
        if (!Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(source, StringComparison.OrdinalIgnoreCase)) return true;

        try
        {
            using var parent = Process.GetProcessById(processId);
            var executable = parent.MainModule?.FileName ?? throw new IOException();
            if (!Executable.Equals(Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase)) return true;
            var target = Path.GetDirectoryName(executable)!;
            if (!File.Exists(Path.Combine(target, "AllyShell.UI.dll"))) return true;
            using var ready = EventWaitHandle.OpenExisting(Ready(id));
            var screen = new InstallWindow();
            using (var shared = MemoryMappedFile.OpenExisting(Ready(id) + ".Theme", MemoryMappedFileRights.Read))
            using (var reader = new BinaryReader(shared.CreateViewStream(0, 0, MemoryMappedFileAccess.Read)))
            {
                var length = reader.ReadInt32();
                if (length > 0) screen.SetTheme(reader.ReadBytes(length));
            }
            screen.Run(progress =>
            {
                ready.Set();
                if (!parent.WaitForExit(60000)) throw new TimeoutException();
                Install(source, target, () =>
                {
                    using var restarted = Process.Start(new ProcessStartInfo(executable)
                    {
                        WorkingDirectory = target, UseShellExecute = false,
                        ArgumentList = { "--updated", code, Environment.ProcessId.ToString() }
                    }) ?? throw new IOException();
                }, progress);
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Güncelleme kurulamadı. AllyShell klasörünü kontrol edin.\n\n{ex.Message}",
                "AllyShell", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        return true;
    }

    // Portable installs may share their directory with unrelated files. Replace
    // only package files, keeping the originals on the same volume for rollback.
    internal static void Install(string source, string target, Action restart, IProgress<int>? progress = null)
    {
        var backup = Directory.CreateDirectory(Path.Combine(target, $".allyshell-rollback-{Guid.NewGuid():N}")).FullName;
        var changed = new Stack<(string Path, string? Original)>();
        try
        {
            var files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
            var last = -1;
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(source, file);
                var path = Path.Combine(target, relative);
                var folder = target;
                foreach (var part in relative.Split(Path.DirectorySeparatorChar).SkipLast(1))
                {
                    folder = Path.Combine(folder, part);
                    if (Directory.CreateDirectory(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Linked installation directory: " + folder);
                }
                string? original = null;
                if (File.Exists(path))
                {
                    original = Path.Combine(backup, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    File.Move(path, original);
                }
                changed.Push((path, original));
                File.Copy(file, path);
                var percent = changed.Count * 100 / files.Length;
                if (percent != last) progress?.Report(last = percent);
            }
            restart();
        }
        catch
        {
            foreach (var (path, original) in changed)
            {
                if (original == null) File.Delete(path);
                else File.Move(original, path, overwrite: true);
            }
            Directory.Delete(backup, true);
            throw;
        }
        try { Directory.Delete(backup, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }

    private static void Cleanup(Guid id)
    {
        try { Directory.Delete(Work(id), true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }
}
