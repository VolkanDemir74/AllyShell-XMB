using System.Net.Http;
using System.Text.Json.Nodes;

namespace AllyShell.UI.Web;

internal static class SteamHome
{
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(7),
        MaxResponseContentBufferSize = 2_000_000
    };

    private static async Task<JsonNode?> ReadAsync(string url)
    {
        try { return JsonNode.Parse(await Client.GetStringAsync(url)); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    internal static async Task<object> LoadAsync(JsonArray? apps)
    {
        var store = ReadAsync("https://store.steampowered.com/api/featuredcategories/?cc=tr&l=turkish");
        // Only public Steam app IDs are sent. The client cannot supply a URL.
        var news = (apps ?? []).Take(3).Select(a => uint.TryParse(a?.ToString(), out var id) ? id : 0u)
            .Where(id => id > 0).Distinct().Select(async id =>
            {
                var data = await ReadAsync($"https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid={id}&count=1&maxlength=1&feeds=steam_community_announcements");
                return new { id, items = data?["appnews"]?["newsitems"] };
            }).ToArray();
        var catalog = await store;
        return new { deals = catalog?["specials"]?["items"], releases = catalog?["new_releases"]?["items"],
            news = await Task.WhenAll(news) };
    }
}
