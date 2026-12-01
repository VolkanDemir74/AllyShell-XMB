using System.IO.Compression;

namespace AllyShell.Core.Audio;

public sealed class SoundPackageManager
{
    public string Root { get; }
    public SoundPackageManager(string? root = null) => Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AllyShell", "SoundPacks");
    public string GetPackagePath(string name) => Path.Combine(Root, name);
    public IEnumerable<string> ListPackages() => Directory.Exists(Root) ? Directory.EnumerateDirectories(Root).Select(Path.GetFileName).Where(name => name is not null).Cast<string>().Order() : [];

    public async Task ImportZipAsync(string zipPath, string packageName)
    {
        if (!File.Exists(zipPath)) throw new FileNotFoundException("Sound package not found", zipPath);
        var destination = GetPackagePath(packageName);
        Directory.CreateDirectory(destination);
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries.Where(e => e.Length > 0 && e.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)))
        {
            var target = Path.GetFullPath(Path.Combine(destination, Path.GetFileName(entry.Name)));
            if (!target.StartsWith(Path.GetFullPath(destination) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            await using var source = entry.Open(); await using var output = File.Create(target); await source.CopyToAsync(output);
        }
    }
}
