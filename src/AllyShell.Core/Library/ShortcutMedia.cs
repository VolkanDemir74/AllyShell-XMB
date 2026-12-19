using System.Text.RegularExpressions;

namespace AllyShell.Core.Library;

public static class ShortcutMedia
{
    private static Dictionary<string, ArtworkSlot> Slots(ArtworkSet a) => new()
    {
        ["icon"] = a.Icon, ["cover"] = a.Cover, ["verticalcover"] = a.VerticalCover,
        ["background"] = a.Hero, ["logo"] = a.Logo, ["preview"] = a.PreviewVideo
    };

    internal static Dictionary<string, string> Links(LibraryEntry item)
    {
        var links = Slots(item.Artwork).Where(pair => pair.Value.Path != null)
            .ToDictionary(pair => pair.Key, pair => pair.Value.Path!);
        if (item.MusicSourceUrl != null) links["music"] = item.MusicSourceUrl;
        return links;
    }

    public static string? YouTubeId(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") return null;
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        var id = uri.IdnHost switch
        {
            "youtu.be" when parts.Length == 1 => parts[0],
            "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com" => parts switch
            {
                ["watch"] => System.Web.HttpUtility.ParseQueryString(uri.Query)["v"],
                ["shorts" or "embed" or "live", var video] => video,
                _ => null
            },
            _ => null
        };
        return id != null && Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{11}\z") ? id : null;
    }

    internal static void Apply(LibraryEntry item, Dictionary<string, string> fields, Func<string, InvalidDataException> error)
    {
        string? Link(string key)
        {
            if (!fields.TryGetValue(key, out var raw)) return null;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                uri.HostNameType != UriHostNameType.Dns || uri.IsLoopback || !uri.Host.Contains('.') ||
                !uri.IsDefaultPort || uri.UserInfo.Length != 0 || raw.Contains('\\') ||
                uri.IdnHost.StartsWith("allyshell.", StringComparison.OrdinalIgnoreCase))
                throw error($"{key} için herkese açık bir HTTPS bağlantısı gerekli.");
            var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
            var valid = key switch
            {
                "music" => ext is ".mp3" or ".ogg" or ".wav" or ".m4a" or ".aac" or ".opus" or ".flac" or ".webm" || YouTubeId(raw) != null,
                "preview" => ext is ".mp4" or ".webm" or ".gif" or ".m4v" || YouTubeId(raw) != null,
                _ => ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".avif"
            };
            if (!valid) throw error(key switch
            {
                "music" => "music için YouTube veya doğrudan ses dosyası bağlantısı gir.",
                "preview" => "preview için YouTube, MP4, WebM veya GIF bağlantısı gir.",
                _ => $"{key} için doğrudan görsel bağlantısı gir (PNG, JPG, WebP, GIF, AVIF)."
            });
            return uri.AbsoluteUri;
        }

        foreach (var (key, slot) in Slots(item.Artwork))
        {
            if (Link(key) is not { } url) continue;
            slot.Path = url;
            slot.Source = ArtworkSource.Manual;
        }
        if (Link("music") is not { } music) return;
        var id = YouTubeId(music);
        item.MusicSourceType = id != null ? MusicSourceType.YouTubeReference : MusicSourceType.OnlineAudioStream;
        item.MusicProvider = item.ThemeMusicProvider = id != null ? "yt-dlp" : "Direct URL";
        item.MusicMediaId = id;
        item.MusicSourceUrl = music;
        item.ThemeMusicUrl = id == null ? music : null;
        item.IsManualMusicAssignment = item.ThemeMusicIsManual = true;
    }
}
