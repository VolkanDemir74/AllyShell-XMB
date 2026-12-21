namespace AllyShell.Core.Library;

public enum ArtworkSource { None, Manual, SteamGridDbSelected, SteamGridDbAutomatic, SteamLocal, SteamOfficial, Executable, Fallback }
public enum LaunchBehavior { HideAndReturn, HideUntilManualReturn, KeepOpen, ShowDesktop }
public enum ShortcutKind { Exe, Lnk, WebUrl, Uri, ChromeApp }
public enum MusicSourceType { None, OnlineAudioStream, YouTubeReference, LocalAudioFile }

public sealed class ArtworkSlot { public string? Path { get; set; } public ArtworkSource Source { get; set; } public bool IsManual => Source == ArtworkSource.Manual; }
public sealed class ArtworkSet { public ArtworkSlot Icon { get; set; } = new(); public ArtworkSlot Cover { get; set; } = new(); public ArtworkSlot VerticalCover { get; set; } = new(); public ArtworkSlot Hero { get; set; } = new(); public ArtworkSlot Logo { get; set; } = new(); public ArtworkSlot PreviewVideo { get; set; } = new(); public ArtworkSlot BackgroundMusic { get; set; } = new(); }

public sealed class LibraryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Source { get; set; }
    public string? Platform { get; set; }
    public string? ReleaseDate { get; set; }
    public string? Developer { get; set; }
    public string? ArtworkSearchName { get; set; }
    public string Category { get; set; } = "Applications";
    public ShortcutKind Kind { get; set; }
    public string Target { get; set; } = "";
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? Browser { get; set; }
    public bool Fullscreen { get; set; } = true;
    public string? ReturnBehavior { get; set; }
    public string? SteamAppId { get; set; }
    public int? SteamGridDbGameId { get; set; }
    public string? ProcessName { get; set; }
    public int SortOrder { get; set; }
    public bool IsFavorite { get; set; }
    public bool IsPinned { get; set; }
    public bool IsHidden { get; set; }
    public bool SuppressAutomaticArtwork { get; set; }
    public string? ThemeMusicUrl { get; set; }
    public string? ThemeMusicProvider { get; set; }
    public bool ThemeMusicIsManual { get; set; }
    public MusicSourceType MusicSourceType { get; set; } = MusicSourceType.None;
    public string? MusicProvider { get; set; }
    public string? MusicMediaId { get; set; }
    public string? MusicSourceUrl { get; set; }
    public string? LocalAudioPath { get; set; }
    public string? MusicTrackTitle { get; set; }
    public string? MusicSearchQuery { get; set; }
    public bool IsManualMusicAssignment { get; set; }
    public LaunchBehavior LaunchBehavior { get; set; } = LaunchBehavior.HideAndReturn;
    public ArtworkSet Artwork { get; set; } = new();

    // A Windows app link may be stored in Games (the editor's default).
    // Shortcuts launched by Explorer often have no matching child process in
    // the link's folder. Keep explicit game process bindings intact.
    public bool UsesShellActivation()
    {
        if (!string.IsNullOrWhiteSpace(ProcessName)) return false;
        var target = Target?.Trim().Trim('"') ?? "";
        return Kind == ShortcutKind.Lnk || (Kind == ShortcutKind.Uri && Source == "InternetShortcut") ||
            target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith("netflix:", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(target), "Netflix.exe", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase) ||
            (Arguments?.Contains("shell:AppsFolder", StringComparison.OrdinalIgnoreCase) ?? false);
    }

    // Availability is checked on each scan. A missing drive must not change IsHidden.
    public bool IsGameExecutableMissing()
    {
        if (Kind != ShortcutKind.Exe ||
            !(string.Equals(Category, "game", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(Category, "games", StringComparison.OrdinalIgnoreCase))) return false;

        var path = Target?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path)) return true;
        path = Environment.ExpandEnvironmentVariables(path);
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.Contains("://")) return false;
        if (!Path.IsPathFullyQualified(path) && !string.IsNullOrWhiteSpace(WorkingDirectory))
            path = Path.Combine(Environment.ExpandEnvironmentVariables(WorkingDirectory.Trim().Trim('"')), path);
        return !File.Exists(path);
    }
}
