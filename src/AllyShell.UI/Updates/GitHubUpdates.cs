using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace AllyShell.UI.Updates;

internal sealed record ReleasePackage(Version Version, Uri Url, long Size, string Sha256);

internal static class GitHubUpdates
{
    private const string Repository = "VolkanDemir74/AllyShell-XMB";
    private const string AssetName = "AllyShell-win-x64.zip";
    internal static readonly Version Current = new(typeof(GitHubUpdates).Assembly.GetName().Version!.ToString(3));
    private static readonly HttpClient Client = new()
    {
        DefaultRequestHeaders = { { "User-Agent", $"AllyShell/{Current}" } },
        Timeout = TimeSpan.FromMinutes(15),
        MaxResponseContentBufferSize = 2 * 1024 * 1024
    };

    internal static async Task<ReleasePackage?> CheckAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var response = await Client.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null; // No stable release yet.
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
        return Parse(json.RootElement, Current);
    }

    internal static ReleasePackage? Parse(JsonElement release, Version installed)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        var number = tag.StartsWith('v') ? tag[1..] : tag;
        if (!Version.TryParse(number, out var version) || version.Build < 0 || version.Revision >= 0 || version.ToString() != number)
            throw new InvalidDataException("Unsupported release tag.");
        if (version <= installed) return null;

        var url = $"https://github.com/{Repository}/releases/download/{tag}/{AssetName}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName || asset.GetProperty("state").GetString() != "uploaded" ||
                asset.GetProperty("browser_download_url").GetString() != url) continue;
            var digest = asset.GetProperty("digest").GetString() ?? "";
            var size = asset.GetProperty("size").GetInt64();
            if (size is > 0 and <= 536870912 && digest.StartsWith("sha256:", StringComparison.Ordinal) &&
                digest.Length == 71 && digest[7..].All(Uri.IsHexDigit))
                return new(version, new Uri(url), size, digest[7..]);
        }
        throw new InvalidDataException("No verified Windows package.");
    }

    internal static async Task DownloadAsync(ReleasePackage package, string work, IProgress<long> progress, CancellationToken token)
    {
        using var response = await Client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        var archive = Path.Combine(work, AssetName);
        await using (var file = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            int read, last = -1;
            while ((read = await input.ReadAsync(buffer, token)) != 0)
            {
                if (file.Position + read > package.Size) throw new InvalidDataException();
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), token);
                var percent = (int)(file.Position * 100 / package.Size);
                if (percent != last)
                {
                    last = percent;
                    progress.Report(file.Position);
                }
            }
            if (file.Position != package.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Package integrity check failed.");
        }
        await Task.Run(() => Extract(archive, Path.Combine(work, "app"), package.Version, token), token);
        File.Delete(archive);
    }

    internal static void Extract(string archive, string destination, Version expected, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Count > 10000 || zip.Entries.Sum(e => e.Length) > 1536L * 1024 * 1024)
            throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        // The framework rejects paths outside the new extraction directory.
        zip.ExtractToDirectory(destination);
        token.ThrowIfCancellationRequested();
        if (!File.Exists(Path.Combine(destination, "AllyShell.UI.exe")) ||
            !File.Exists(Path.Combine(destination, "Assets", "Frontend", "MaXMB", "index.html")) ||
            AssemblyName.GetAssemblyName(Path.Combine(destination, "AllyShell.UI.dll")).Version?.ToString(3) != expected.ToString())
            throw new InvalidDataException("Incorrect AllyShell package.");
    }
}
