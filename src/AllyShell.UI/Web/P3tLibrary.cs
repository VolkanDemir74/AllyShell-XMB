using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using AllyShell.Core.Data;

namespace AllyShell.UI.Web;

internal sealed class P3tLibrary(Func<string, string?> asset)
{
    private sealed record Theme(long Size, DateTime Modified, string Key, string Directory, object View);
    private readonly Dictionary<string, Theme> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    private Theme Load(string path, bool import)
    {
        var source = new FileInfo(path);
        var size = source.Length;
        var modified = source.LastWriteTimeUtc;
        if (!import && _cache.TryGetValue(path, out var cached) && cached.Size == size &&
            cached.Modified == modified && Directory.Exists(cached.Directory)) return cached;
        if (!source.Extension.Equals(".p3t", StringComparison.OrdinalIgnoreCase) || size is < 64 or > 64 * 1024 * 1024)
            throw new InvalidDataException("Geçersiz dosya veya 64 MB sınırı aşıldı.");
        using var input = source.OpenRead();
        var bytes = new byte[(int)size];
        input.ReadExactly(bytes);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var key = "p3t:" + hash;
        var folder = Directory.CreateDirectory(Path.Combine(AllyShellPaths.Themes, "Extracted", hash)).FullName;
        var view = new P3tReader(bytes, folder, asset).Read(key, Path.GetFileNameWithoutExtension(path));
        if (import && !string.Equals(source.DirectoryName, AllyShellPaths.Themes, StringComparison.OrdinalIgnoreCase))
        {
            path = Path.Combine(AllyShellPaths.Themes, source.Name);
            if (File.Exists(path))
            {
                using var existing = File.OpenRead(path);
                if (existing.Length != size || Convert.ToHexStringLower(SHA256.HashData(existing)) != hash)
                    path = Path.Combine(AllyShellPaths.Themes, hash + ".p3t");
            }
            if (!File.Exists(path))
            {
                using var dest = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                dest.Write(bytes);
            }
            modified = File.GetLastWriteTimeUtc(path);
        }
        return _cache[path] = new Theme(size, modified, key, folder, view);
    }

    internal object Scan(string[]? selected = null)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(AllyShellPaths.Themes);
            var errors = new List<string>();
            var imported = new HashSet<string>();
            if (selected != null)
            {
                foreach (var file in selected)
                {
                    try { imported.Add(Load(file, true).Key); }
                    catch (Exception e) when (IsFileError(e)) { errors.Add(Path.GetFileName(file)); }
                }
            }
            var themes = new Dictionary<string, object>();
            foreach (var file in Directory.EnumerateFiles(AllyShellPaths.Themes, "*.p3t").Order(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var theme = Load(file, false);
                    themes.TryAdd(theme.Key, theme.View);
                }
                catch (Exception e) when (IsFileError(e)) { Debug.WriteLine(e); }
            }
            foreach (var path in _cache.Keys.Where(p => !File.Exists(p)).ToArray()) _cache.Remove(path);
            return selected == null ? themes.Values : new { themes = themes.Values, imported, errors };
        }
    }

    internal void OpenAssets(string? key)
    {
        var theme = _cache.Values.FirstOrDefault(t => t.Key == key) ?? throw new InvalidDataException("Tema bulunamadı.");
        Process.Start(new ProcessStartInfo(theme.Directory) { UseShellExecute = true })?.Dispose();
    }

    private static bool IsFileError(Exception e) => e is IOException or UnauthorizedAccessException or
        InvalidDataException or ArgumentException or OverflowException or NotSupportedException or
        System.Runtime.InteropServices.COMException;
}
