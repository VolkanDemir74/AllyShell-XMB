using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AllyShell.Core.Integrations;

// Only the selected game requests a clip. No library scan or Steam account is needed.
public sealed class SteamMicrotrailers(string cacheDirectory)
{
    public string CacheDirectory => cacheDirectory;
    private const int MaxClip = 12 * 1024 * 1024;
    private const long CacheLimit = 256L * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        MaxResponseContentBufferSize = MaxClip
    };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<uint, DateTime> _retryAt = [];

    public async Task<string?> GetAsync(uint appId, CancellationToken cancellation)
    {
        if (appId == 0) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var file = new FileInfo(Path.Combine(cacheDirectory, $"{appId}.webm"));
            if (file.Exists && file.Length is > 4 and <= MaxClip) return file.FullName;
            if (_retryAt.GetValueOrDefault(appId) > DateTime.UtcNow) return null;
            var uri = await ResolveAsync(appId, token).ConfigureAwait(false);
            if (uri is null)
            {
                _retryAt[appId] = DateTime.UtcNow.AddHours(6);
                return null;
            }

            using var response = await Client.GetAsync(uri, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            if (response.Content.Headers.ContentType?.MediaType != "video/webm" ||
                bytes is not [0x1a, 0x45, 0xdf, 0xa3, ..]) throw new InvalidDataException("Invalid Steam preview");

            var folder = Directory.CreateDirectory(cacheDirectory);
            var temp = file.FullName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, token).ConfigureAwait(false);
                File.Move(temp, file.FullName, overwrite: true);
            }
            finally { File.Delete(temp); }
            _retryAt.Remove(appId);
            Trim(folder, file.Name);
            return file.FullName;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or
                                   UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            _retryAt[appId] = DateTime.UtcNow.AddMinutes(2);
            return null;
        }
        finally { _gate.Release(); }
    }

    public sealed record Candidate(uint AppId, string Name);

    public static async Task<List<Candidate>> SearchAsync(string term, CancellationToken token)
    {
        term = term.Trim();
        if (term.Length is 0 or > 160) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var region = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName;
        var url = $"https://store.steampowered.com/api/storesearch/?l=english&cc={region}&term={Uri.EscapeDataString(term)}";
        using var search = JsonDocument.Parse(await Client.GetByteArrayAsync(url, timeout.Token).ConfigureAwait(false));
        if (!search.RootElement.TryGetProperty("items", out var matches)) return [];
        var ids = matches.EnumerateArray()
            .Where(m => m.TryGetProperty("type", out var type) && type.GetString() == "app")
            .Select(m => m.GetProperty("id").GetUInt32()).Distinct().Take(12).ToArray();
        if (ids.Length == 0) return [];

        // Store search also includes DLC, demos, bundles and soundtracks.
        // Offer only games with a usable clip in the current region.
        using var details = await BrowseAsync(ids, timeout.Token).ConfigureAwait(false);
        var candidates = new List<Candidate>();
        foreach (var item in StoreItems(details))
        {
            if (!item.TryGetProperty("appid", out var id) || !id.TryGetUInt32(out var appId) || !ids.Contains(appId) ||
                !item.TryGetProperty("type", out var type) || type.GetInt32() != 0 ||
                !item.TryGetProperty("name", out var name) || name.GetString() is not { Length: > 0 } title ||
                ClipUri(item, appId) is null) continue;
            candidates.Add(new(appId, title));
        }
        return candidates;
    }

    private static async Task<JsonDocument> BrowseAsync(uint[] ids, CancellationToken token)
    {
        var query = JsonSerializer.Serialize(new
        {
            ids = ids.Select(id => new { appid = id }),
            context = new { language = "english", country_code = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName },
            data_request = new { include_trailers = true }
        });
        const string endpoint = "https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=";
        var json = await Client.GetByteArrayAsync(endpoint + Uri.EscapeDataString(query), token).ConfigureAwait(false);
        return JsonDocument.Parse(json);
    }

    private static IEnumerable<JsonElement> StoreItems(JsonDocument document) =>
        document.RootElement.TryGetProperty("response", out var response) &&
        response.TryGetProperty("store_items", out var items) ? items.EnumerateArray() : [];

    private static async Task<Uri?> ResolveAsync(uint appId, CancellationToken token)
    {
        using var document = await BrowseAsync([appId], token).ConfigureAwait(false);
        foreach (var item in StoreItems(document))
            if (item.TryGetProperty("appid", out var id) && id.TryGetUInt32(out var actual) && actual == appId)
                return ClipUri(item, appId);
        return null;
    }

    private static Uri? ClipUri(JsonElement item, uint appId)
    {
        if (item.TryGetProperty("trailers", out var trailers))
        {
            foreach (var group in new[] { "highlights", "other_trailers" })
            {
                if (!trailers.TryGetProperty(group, out var list)) continue;
                foreach (var trailer in list.EnumerateArray())
                {
                    if (!trailer.TryGetProperty("microtrailer", out var sources)) continue;
                    foreach (var source in sources.EnumerateArray())
                    {
                        if (source.TryGetProperty("filename", out var name) && name.GetString() is string path &&
                            path.StartsWith($"{appId}/", StringComparison.Ordinal) &&
                            Regex.IsMatch(path, @"\A[0-9a-zA-Z_/-]+/microtrailer\.webm\z"))
                            return new Uri("https://video.fastly.steamstatic.com/store_trailers/" + path);
                    }
                }
            }
        }
        return null;
    }

    private static void Trim(DirectoryInfo folder, string current)
    {
        var files = folder.GetFiles("*.webm").Where(f => uint.TryParse(Path.GetFileNameWithoutExtension(f.Name), out _)).ToArray();
        var size = files.Sum(f => f.Length);
        foreach (var old in files.Where(f => f.Name != current).OrderBy(f => f.LastWriteTimeUtc))
        {
            if (size <= CacheLimit) break;
            try { var length = old.Length; old.Delete(); size -= length; }
            catch (IOException) { /* A playing video can be locked until selection changes. */ }
        }
    }
}
