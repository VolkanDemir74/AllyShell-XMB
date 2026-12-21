using System.Text.Json;
using System.Text.RegularExpressions;

namespace AllyShell.Core.Library;

public sealed record ShortcutRow(string Name, string Target, string Category, ShortcutKind Kind, string? Description,
    string? Arguments, Dictionary<string, string> Media, bool Duplicate);
public sealed record ShortcutPreview(Guid Token, string Json, ShortcutRow[] Rows);

public sealed class ShortcutImport(LibraryRepository library)
{
    private Guid _token;
    private List<LibraryEntry>? _pending;

    public async Task<(int Added, int Duplicates, List<string> Copies, List<string> Skipped)> AddGameFilesAsync(IEnumerable<string> paths)
    {
        var items = new List<LibraryEntry>();
        var copies = new List<string>();
        var skipped = new List<string>();
        HashSet<string>? installed = null;
        var duplicates = 0;
        foreach (var path in paths)
        {
            try
            {
                var item = GameFileShortcut.Read(path);
                if (SteamGameDiscovery.LinkedAppId(item) is { } id)
                {
                    installed ??= SteamGameDiscovery.Discover().Select(game => game.AppId).ToHashSet();
                    if (installed.Contains(id)) { duplicates++; continue; }
                }
                if (item.Kind == ShortcutKind.Lnk) copies.Add(Path.GetFileName(path));
                items.Add(item);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                skipped.Add(Path.GetFileName(path));
            }
        }
        var added = items.Count == 0 ? 0 : await library.AppendAsync(items);
        return (added, duplicates + items.Count - added, copies, skipped);
    }

    public async Task<ShortcutPreview> PreviewAsync(string json)
    {
        _pending = null;
        if (json.Length > 65536) throw new InvalidDataException("JSON en fazla 65.536 karakter olabilir.");
        json = json.Trim().TrimStart('\uFEFF').Trim();
        if (json.StartsWith("```") && json.EndsWith("```") && json.IndexOf('\n') is var line && line >= 3 && line < json.Length - 3)
            json = json[(line + 1)..^3].Trim();
        if (json.Length == 0) throw new InvalidDataException("Önce bir kısayol JSON’u yapıştır.");
        List<LibraryEntry> items;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 5 });
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("shortcuts", out var list))
            {
                if (root.EnumerateObject().Count() != 1 || list.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("shortcuts tek alan olmalı ve bir liste içermeli.");
                root = list;
            }
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() is < 1 or > 50)
                throw new InvalidDataException("Bir seferde 1–50 kısayol ekleyebilirsin.");
            items = root.ValueKind == JsonValueKind.Array
                ? root.EnumerateArray().Select(Parse).ToList() : [Parse(root, 0)];
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"JSON okunamadı (satır {e.LineNumber + 1}). Tırnakları, virgülleri ve dosya yollarını kontrol et.");
        }

        var entries = await library.ReadForImportAsync();
        var rows = new List<ShortcutRow>();
        var pending = new List<LibraryEntry>();
        foreach (var item in items)
        {
            var duplicate = Exists(entries, item);
            rows.Add(new(item.Name, item.Target, item.Category, item.Kind, item.Description,
                item.Arguments, ShortcutMedia.Links(item), duplicate));
            if (!duplicate) { pending.Add(item); entries.Add(item); }
        }
        _pending = pending;
        _token = Guid.NewGuid();
        return new(_token, json, rows.ToArray());
    }

    public Task<int> ConfirmAsync(Guid token)
    {
        if (_pending is null || token != _token) throw new InvalidDataException("Lütfen yeniden önizle.");
        var items = _pending;
        _pending = null;
        return library.AppendAsync(items);
    }

    internal static bool Exists(List<LibraryEntry> entries, LibraryEntry item) =>
        entries.Any(x => NormalizeCategory(x.Category) == item.Category &&
            (x.Arguments?.Trim() ?? "") == (item.Arguments ?? "") &&
            SameTarget(x.Target, item.Target, item.Kind));

    private static bool SameTarget(string? existing, string target, ShortcutKind kind)
    {
        if (string.IsNullOrWhiteSpace(existing)) return false;
        existing = existing.Trim().Trim('"');
        if (kind is ShortcutKind.WebUrl or ShortcutKind.ChromeApp)
            return Uri.TryCreate(existing, UriKind.Absolute, out var url) && url.AbsoluteUri == target;
        if (kind is ShortcutKind.Exe or ShortcutKind.Lnk)
            existing = Environment.ExpandEnvironmentVariables(existing).Replace('/', '\\');
        return string.Equals(existing, target, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeCategory(string? value) => value?.ToLowerInvariant() switch
    {
        null or "applications" => "network", "games" => "game", var id => id
    };

    private static LibraryEntry Parse(JsonElement obj, int index)
    {
        InvalidDataException Error(string reason) => new($"{index + 1}. kısayol • {reason}");
        if (obj.ValueKind != JsonValueKind.Object) throw Error("Bir JSON nesnesi bekleniyor.");
        var fields = new Dictionary<string, string>();
        void Add(JsonProperty p, bool artwork = false)
        {
            var key = p.Name.ToLowerInvariant();
            key = key switch { "args" => "arguments", "video" or "previewvideo" => "preview", "hero" => "background", _ => key };
            if (key is not ("icon" or "cover" or "verticalcover" or "logo" or "background") &&
                (artwork || key is not ("name" or "target" or "category" or "kind" or "description" or "arguments" or "music" or "preview")))
                throw Error($"Desteklenmeyen alan ({p.Name[..Math.Min(40, p.Name.Length)]}).");
            string value;
            if (key == "arguments" && p.Value.ValueKind == JsonValueKind.Array)
                value = string.Join(' ', p.Value.EnumerateArray().Select(a => a.ValueKind == JsonValueKind.String
                    ? QuoteArgument(a.GetString()!) : throw Error("arguments listesi yalnızca metin içerebilir.")));
            else if (p.Value.ValueKind == JsonValueKind.String) value = p.Value.GetString()!.Trim();
            else throw Error($"{key} metin olmalı.");
            var max = key switch { "name" => 100, "description" => 300, "arguments" => 4096, "category" or "kind" => 32, _ => 2048 };
            if (value.Length > max || value.Any(char.IsControl) || Regex.IsMatch(value, @"[\u202A-\u202E\u2066-\u2069]"))
                throw Error($"{key} en fazla {max} karakterlik tek satır olmalı.");
            if (!fields.TryAdd(key, value)) throw Error($"{key} iki kez yazılmış.");
        }
        var hasArtwork = false;
        foreach (var p in obj.EnumerateObject())
        {
            if (!p.Name.Equals("artwork", StringComparison.OrdinalIgnoreCase)) { Add(p); continue; }
            if (hasArtwork || p.Value.ValueKind != JsonValueKind.Object) throw Error("artwork tek bir nesne olmalı.");
            hasArtwork = true;
            foreach (var slot in p.Value.EnumerateObject()) Add(slot, artwork: true);
        }
        var name = fields.GetValueOrDefault("name");
        var target = fields.GetValueOrDefault("target");
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(target)) throw Error("name ve target gerekli.");
        var category = NormalizeCategory(fields.GetValueOrDefault("category"));
        if (category is not ("home" or "photo" or "music" or "video" or "tvvideo" or "game" or "network"))
            throw Error("category için home, photo, music, video, tvvideo, game veya network kullan.");

        ShortcutKind kind;
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" &&
            uri.Host.Length > 0 && uri.UserInfo.Length == 0 && !target.Contains('\\'))
        {
            target = uri.AbsoluteUri;
            kind = ShortcutKind.WebUrl;
        }
        else if (Regex.IsMatch(target, @"^(ms-settings:[a-z0-9-]*|spotify:[a-z0-9:]*|netflix:|steam://(run|rungameid)/[0-9]+|shell:AppsFolder\\[a-z0-9._!-]+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            kind = ShortcutKind.Uri;
        else
        {
            target = Regex.Replace(target, @"^%(USERPROFILE|LOCALAPPDATA|APPDATA|ProgramFiles|ProgramFiles\(x86\)|ProgramData|SystemRoot|PUBLIC)%[\\/]",
                m => Environment.ExpandEnvironmentVariables(m.Value), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Replace('/', '\\');
            if (!Regex.IsMatch(target, @"^[a-zA-Z]:\\[^:*?""<>|]+$")) throw Error("Geçerli bir web adresi, uygulama bağlantısı veya tam .exe / .lnk yolu gir.");
            target = Path.GetFullPath(target);
            kind = Path.GetExtension(target).ToLowerInvariant() switch
            {
                ".exe" => ShortcutKind.Exe, ".lnk" => ShortcutKind.Lnk,
                _ => throw Error("Yerel dosya .exe veya .lnk olmalı.")
            };
            if (!File.Exists(target)) throw Error("Dosya bu cihazda bulunamadı. target yolunu kontrol et.");
        }
        if (fields.TryGetValue("kind", out var requested))
        {
            if (kind == ShortcutKind.WebUrl && requested.Equals("ChromeApp", StringComparison.OrdinalIgnoreCase)) kind = ShortcutKind.ChromeApp;
            if (!requested.Equals(kind.ToString(), StringComparison.OrdinalIgnoreCase)) throw Error($"Hedef türü {kind} olmalı.");
        }
        if (category == "game" && kind is not (ShortcutKind.Exe or ShortcutKind.Lnk))
            throw Error("Oyunlar için .exe veya .lnk kullan. Bağlantılar için home veya network seç.");
        var arguments = fields.GetValueOrDefault("arguments");
        if (!string.IsNullOrEmpty(arguments) && kind is not (ShortcutKind.Exe or ShortcutKind.Lnk))
            throw Error("arguments yalnızca .exe ve .lnk hedeflerinde kullanılabilir.");
        var item = new LibraryEntry
        {
            Name = name, Target = target, Kind = kind, Category = category, Description = fields.GetValueOrDefault("description"),
            Arguments = arguments, Platform = "PC", Source = "Manual"
        };
        ShortcutMedia.Apply(item, fields, Error);
        return item;
    }

    // Windows command-line quoting for the array form. Raw strings already contain their own quoting.
    private static string QuoteArgument(string value)
    {
        if (value.Length > 0 && !value.Any(c => c is ' ' or '"' or '\t')) return value;
        var result = new System.Text.StringBuilder("\"");
        var slashes = 0;
        foreach (var c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? 2 * slashes + 1 : slashes).Append(c);
            slashes = 0;
        }
        return result.Append('\\', 2 * slashes).Append('"').ToString();
    }
}
