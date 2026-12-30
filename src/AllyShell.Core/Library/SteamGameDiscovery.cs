using System.Text.RegularExpressions;
namespace AllyShell.Core.Library;
public sealed record SteamGame(string AppId, string Name, string InstallDirectory, string? CoverPath = null, string? BackgroundPath = null, string? LogoPath = null);
public static class SteamGameDiscovery
{
    public static IEnumerable<SteamGame> Discover()
    {
        var roots = new[]
        {
            RegisteredSteamPath(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam")
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            var paths = ParseLibraryPaths(vdf).Prepend(root);
            foreach (var path in paths)
            {
                var apps = Path.Combine(path, "steamapps");
                if (!Directory.Exists(apps) || !scanned.Add(Path.GetFullPath(apps))) continue;
                var cache = Path.Combine(root, "appcache", "librarycache");
                foreach (var game in ReadInstalledGames(apps, cache))
                    if (seen.Add(game.AppId)) yield return game;
            }
        }
    }

    private static string? RegisteredSteamPath()
    {
        try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static IEnumerable<SteamGame> ReadInstalledGames(string apps, string cache)
    {
        const uint fullyInstalled = 4, uninstalled = 1, uninstalling = 2048;
        string[] manifests;
        try { manifests = Directory.GetFiles(apps, "appmanifest_*.acf"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var acf in manifests)
        {
            string text;
            try { text = File.ReadAllText(acf); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            var id = Match(text, "appid");
            var name = Match(text, "name");
            var install = Match(text, "installdir");
            if (id is null || !uint.TryParse(id, out _) || name is null || install is null || IsTool(name)) continue;
            // An installed game can also have update flags, e.g. 6 = installed + update required.
            if (!uint.TryParse(Match(text, "StateFlags"), out var state) ||
                (state & fullyInstalled) == 0 || (state & (uninstalled | uninstalling)) != 0) continue;
            // Steam's registry path can use forward slashes, while Win32
            // reports the running executable with backslashes.
            var directory = Path.GetFullPath(Path.Combine(apps, "common", install));
            if (!Directory.Exists(directory)) continue;
            yield return new SteamGame(id, name, directory,
                FirstExisting(Path.Combine(cache, $"{id}_header.jpg"), Path.Combine(cache, $"{id}_library_600x900.jpg")),
                FirstExisting(Path.Combine(cache, $"{id}_library_hero.jpg"), Path.Combine(cache, id, "library_hero.jpg"), Path.Combine(cache, $"{id}_library_hero_blur.jpg")),
                FirstExisting(Path.Combine(cache, $"{id}_logo.png"), Path.Combine(cache, id, "logo.png")));
        }
    }

    // Older artwork and favorite records may only have the launch URI.
    public static string? LinkedAppId(LibraryEntry entry)
    {
        // A manual executable can have a Steam ID purely for artwork lookup.
        if (entry.Kind is ShortcutKind.Exe or ShortcutKind.Lnk && !string.IsNullOrWhiteSpace(entry.Target) &&
            !entry.Target.StartsWith("steam://", StringComparison.OrdinalIgnoreCase)) return null;
        if (uint.TryParse(entry.SteamAppId, out var appId) && appId > 0) return appId.ToString();
        var match = Regex.Match(entry.Target ?? "", @"^steam://(?:rungameid|run)/([0-9]+)(?:[/?#]|$)", RegexOptions.IgnoreCase);
        // A non-Steam shortcut can use a 64-bit game ID instead of a Steam AppID.
        if (uint.TryParse(match.Groups[1].Value, out appId) && appId > 0) return appId.ToString();
        return string.Equals(entry.Source, "Steam", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(entry.Id, out appId) && appId > 0 ? appId.ToString() : null;
    }
    private static bool IsTool(string name)=>name.Contains("Steamworks Common Redistributables",StringComparison.OrdinalIgnoreCase)||name.Contains("Dedicated Server",StringComparison.OrdinalIgnoreCase);
    private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);
    private static IEnumerable<string> ParseLibraryPaths(string file)
    {
        if (!File.Exists(file)) yield break;
        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach(Match m in Regex.Matches(text,"\\\"path\\\"\\s*\\\"([^\\\"]+)\\\"",RegexOptions.IgnoreCase)) yield return m.Groups[1].Value.Replace("\\\\","\\");
    }
    private static string? Match(string t,string key) => Regex.Match(t,$"\\\"{key}\\\"\\s*\\\"([^\\\"]*)\\\"",RegexOptions.IgnoreCase).Groups[1].Value is var v && !string.IsNullOrWhiteSpace(v) ? v : null;
}
