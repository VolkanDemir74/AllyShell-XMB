namespace AllyShell.Core.Data;

public static class AllyShellPaths
{
    public static string Root => Environment.GetEnvironmentVariable("ALLYSHELL_DATA_ROOT") is { Length: > 0 } custom
        ? Path.GetFullPath(custom)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AllyShell");
    public static string Artwork => Path.Combine(Root, "Artwork");
    public static string CustomArtwork => Path.Combine(Artwork, "Custom");
    public static string SteamArtwork => Path.Combine(Artwork, "Steam");
    public static string SteamGridDbArtwork => Path.Combine(Artwork, "SteamGridDB");
    public static string RawgArtwork => Path.Combine(Artwork, "RAWG");
    public static string ThumbnailCache => Path.Combine(Root, "Cache", "Thumbnails");
    public static string Themes => Path.Combine(Root, "Themes");
    public static string LibraryFile => Path.Combine(Root, "library.json");
    public static string ShortcutsFile => Path.Combine(Root, "shortcuts.json");
    public static string PlaytimeFile => Path.Combine(Root, "playtime.json");
    public static string SecretFile => Path.Combine(Root, "steamgriddb.key");
    public static string RawgSecretFile => Path.Combine(Root, "rawg.key");
    public static string TheGamesDbSecretFile => Path.Combine(Root, "thegamesdb.key");
    public static string YouTubeSecretFile => Path.Combine(Root, "youtube.key");
    public static void EnsureCreated() { foreach (var path in new[] { Root, CustomArtwork, SteamArtwork, SteamGridDbArtwork, RawgArtwork, ThumbnailCache, Themes }) Directory.CreateDirectory(path); }
}
