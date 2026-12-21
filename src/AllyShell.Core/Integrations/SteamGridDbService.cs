using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using AllyShell.Core.Data;
using AllyShell.Core.Security;

namespace AllyShell.Core.Integrations;

public enum SteamGridDbArtworkType { Grid, Hero, Logo, Icon }
public sealed record SteamGridDbGame(int Id, string Name, bool Verified);
public sealed record SteamGridDbArtwork(long Id, string Url, string Thumb, int Width, int Height, int Score);
public sealed class SteamGridDbException(string message, HttpStatusCode? status = null, Exception? inner = null) : Exception(message, inner)
{ public HttpStatusCode? StatusCode { get; } = status; }

public sealed class SteamGridDbService : IDisposable
{
    private readonly HttpClient _api = new() { BaseAddress = new Uri("https://www.steamgriddb.com/api/v2/"), Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _downloads = new() { Timeout = TimeSpan.FromSeconds(30) };
    public bool Enabled { get; set; } = true;
    public void SetApiKey(string key) { AllyShellPaths.EnsureCreated(); DpapiSecretStore.Save(AllyShellPaths.SecretFile, NormalizeKey(key)); }

    public async Task<bool> TestAsync(CancellationToken token = default)
    { using var response = await SendApiAsync(HttpMethod.Get, "grids/game/1?types=static&nsfw=false&humor=false&epilepsy=false", "connection-test", token); if (!response.IsSuccessStatusCode) throw ErrorFor(response.StatusCode, "connection-test"); return true; }

    public async Task<SteamGridDbGame?> ResolveSteamAppAsync(string appId, CancellationToken token = default)
        => (await ReadAsync<SteamGridDbGame>($"games/steam/{Uri.EscapeDataString(appId)}", "resolve-steam-app", token)).FirstOrDefault();
    public Task<IReadOnlyList<SteamGridDbGame>> SearchAsync(string name, CancellationToken token = default)
        => ReadAsync<SteamGridDbGame>("search/autocomplete/" + Uri.EscapeDataString(name), "search-game", token);

    public async Task<IReadOnlyList<SteamGridDbArtwork>> GetArtworkAsync(int gameId, SteamGridDbArtworkType type, CancellationToken token = default)
    {
        var segment = type switch { SteamGridDbArtworkType.Grid => "grids", SteamGridDbArtworkType.Hero => "heroes", SteamGridDbArtworkType.Logo => "logos", _ => "icons" };
        var dimensions = type == SteamGridDbArtworkType.Grid ? "&dimensions=920x430,460x215" : "";
        var result = await ReadAsync<SteamGridDbArtwork>($"{segment}/game/{gameId}?types=static&nsfw=false&humor=false&epilepsy=false{dimensions}", $"list-{segment}", token);
        if (type == SteamGridDbArtworkType.Grid) result = result.Where(x => x.Width > x.Height && x.Width >= 460 && x.Width / (double)x.Height is >= 1.8 and <= 2.3).ToArray();
        return result.OrderByDescending(x => x.Width == 920 && x.Height == 430).ThenByDescending(x => x.Score).ThenByDescending(x => x.Width * x.Height).ToArray();
    }

    public async Task<string> DownloadAsync(SteamGridDbArtwork artwork, string entryId, SteamGridDbArtworkType type, CancellationToken token = default, bool vertical = false)
    {
        AllyShellPaths.EnsureCreated();
        var extension = Path.GetExtension(new Uri(artwork.Url).AbsolutePath); if (string.IsNullOrWhiteSpace(extension)) extension = ".png";
        var folder = Path.Combine(AllyShellPaths.SteamGridDbArtwork, entryId); Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, (vertical ? "vertical" : type.ToString().ToLowerInvariant()) + extension);
        using var response = await _downloads.GetAsync(artwork.Url, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode) throw ErrorFor(response.StatusCode, "artwork-download");
        await using var input = await response.Content.ReadAsStreamAsync(token); await using var output = File.Create(path); await input.CopyToAsync(output, token); return path;
    }

    private async Task<IReadOnlyList<T>> ReadAsync<T>(string endpoint, string operation, CancellationToken token)
    {
        using var response = await SendApiAsync(HttpMethod.Get, endpoint, operation, token);
        if (!response.IsSuccessStatusCode) throw ErrorFor(response.StatusCode, operation);
        await using var stream = await response.Content.ReadAsStreamAsync(token); using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        if (!document.RootElement.TryGetProperty("data", out var data)) return [];
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        if (data.ValueKind == JsonValueKind.Array) return JsonSerializer.Deserialize<T[]>(data.GetRawText(), options) ?? [];
        var one = JsonSerializer.Deserialize<T>(data.GetRawText(), options); return one is null ? [] : [one];
    }

    private async Task<HttpResponseMessage> SendApiAsync(HttpMethod method, string endpoint, string operation, CancellationToken token)
    {
        var key = NormalizeKey(DpapiSecretStore.Load(AllyShellPaths.SecretFile) ?? "");
        if (!Enabled || key.Length == 0) throw new SteamGridDbException("SteamGridDB API key is missing.");
        DebugLog(operation, method, endpoint, null, key.Length);
        try { for (var attempt = 0; ; attempt++) { using var request = new HttpRequestMessage(method, endpoint); request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key); var response = await _api.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token); DebugLog(operation, method, endpoint, response.StatusCode, key.Length); if ((int)response.StatusCode != 429 || attempt >= 2) return response; var wait = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(2); response.Dispose(); await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 1, 30)), token); } }
        catch (HttpRequestException ex) { throw new SteamGridDbException("SteamGridDB connection failed.", null, ex); }
    }

    private static string NormalizeKey(string key) { key = key.Trim(); return key.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? key[7..].Trim() : key; }
    private static SteamGridDbException ErrorFor(HttpStatusCode status, string operation) => status switch
    {
        HttpStatusCode.Unauthorized => new("SteamGridDB API key is invalid (401 Unauthorized).", status),
        HttpStatusCode.Forbidden => new("SteamGridDB denied this request (403 Forbidden).", status),
        HttpStatusCode.NotFound => new("SteamGridDB could not find the requested game or artwork (404 Not Found).", status),
        (HttpStatusCode)429 => new("SteamGridDB rate limit was reached (429 Too Many Requests).", status),
        _ => new SteamGridDbException($"SteamGridDB {operation} failed with HTTP {(int)status} {status}.", status)
    };
    [System.Diagnostics.Conditional("DEBUG")]
    private static void DebugLog(string operation, HttpMethod method, string endpoint, HttpStatusCode? status, int keyLength)
        => System.Diagnostics.Debug.WriteLine($"SteamGridDB service={nameof(SteamGridDbService)} operation={operation} method={method} endpoint={endpoint} status={(status is null ? "pending" : $"{(int)status} {status}")} auth=true scheme=Bearer keyPresent={keyLength > 0} keyLength={keyLength}");
    public void Dispose() { _api.Dispose(); _downloads.Dispose(); }
}
