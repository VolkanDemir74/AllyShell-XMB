using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using AllyShell.Core.Launching;
using AllyShell.Core.Library;
using AllyShell.Core.Data;
using AllyShell.Core.Integrations;
using AllyShell.Core.Security;
using AllyShell.UI.Updates;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace AllyShell.UI.Web;

internal sealed class WebViewBridge(WebView2 webView, Window window)
{
    private const string SecretMask = "••••••••";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly string _logPath = Path.Combine(AllyShellPaths.Root, "Logs", "webview.log");
    private readonly string _profilePath = Path.Combine(AllyShellPaths.Root, "frontend-profile.json");
    private readonly string _settingsPath = Path.Combine(AllyShellPaths.Root, "frontend-settings.json");
    private readonly ConcurrentDictionary<string, string> _assets = new(StringComparer.OrdinalIgnoreCase);
    private P3tLibrary? _ps3Themes;
    private P3tLibrary Ps3Themes => _ps3Themes ??= new P3tLibrary(AssetUri);
    private sealed record OnlineStream(Uri Url, Dictionary<string,string> Headers, string ContentType, string Format, DateTimeOffset ExpiresAt, string MediaId);
    private sealed record ResolvedAudio(bool ok, string url, string mediaId, string format, string contentType, DateTimeOffset expiresAt);
    private readonly ConcurrentDictionary<string, OnlineStream> _onlineStreams = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ResolvedAudio> _resolvedAudio = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<ResolvedAudio>>> _resolveInflight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, SteamGridDbArtwork> _artworkResults = new();
    private readonly ConcurrentDictionary<long, string> _artworkTargets = new();
    private readonly GameSessionService _session = new();
    private bool _previewHostMapped;
    private readonly SteamMicrotrailers _previews = new(Path.Combine(AllyShellPaths.Root, "Cache", "SteamMicrotrailers"));
    private CancellationTokenSource? _previewRequest;
    private readonly SteamGridDbService _steamGridDb = new();
    private readonly LibraryRepository _library = new();
    private ShortcutImport? _shortcutImport;
    private CancellationTokenSource? _shortcutVideo;
    private readonly SemaphoreSlim _profileGate = new(1, 1);
    private ReleasePackage? _offeredUpdate;
    private CancellationTokenSource? _updateDownload;
    private readonly SemaphoreSlim _settingsGate = new(1, 1);
    private readonly object _logLock = new();
    private CancellationTokenSource? _launchCancellation;
    private bool _launchPending;
    private string? _activeGameId;
    private LibraryEntry? _lastGame;
    internal string? ActiveGameId => _activeGameId;
    private ProgramReturn? _program;
    internal bool WebAppActive => _program?.IsWebApp == true;
    internal bool IsWebAppWindow(nint hwnd, int pid) => _program?.OwnsWindow(hwnd, pid) == true;
    internal bool ReturnFromProgram()
    {
        if (_program is not { } program) return false;
        program.Return();
        return true;
    }
    private CancellationTokenSource? _scrapeCancellation;
    private readonly object _scrapeLock = new();
    private object _scrapeStatus = new { running = false };
    private readonly List<string> _musicScrapeErrors = [];
    public event Action<bool>? ExternalInputSuspensionChanged;
    public bool HomeAvailable { get; private set; }
    internal TimeSpan GameLaunchTimeout => _session.LaunchTimeout;
    public bool IsHomeTarget(int pid) => HomeAvailable && _session.TracksProcess(pid);
    internal nint FindGameWindow(bool forStartup = false) => HomeAvailable ? _session.FindGameWindow(forStartup) : 0;

    public string InitializeReleaseLog()
    {
        var assembly = typeof(WebViewBridge).Assembly.GetName();
        var version = assembly.Version?.ToString() ?? "unknown";
        AppendLog("startup", $"Backend started build={version} startedAt={DateTimeOffset.Now:O} baseDirectory={AppContext.BaseDirectory} logPath={_logPath}");
        return _logPath;
    }

    public void Attach()
    {
        webView.WebMessageReceived += OnWebMessageReceived;
        // WebView2 needs an existing directory before the first navigation.
        // An unavailable optional media cache must never disable the XMB.
        try
        {
            var folder = Directory.CreateDirectory(_previews.CacheDirectory);
            webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "allyshell.previews", folder.FullName, CoreWebView2HostResourceAccessKind.DenyCors);
            _previewHostMapped = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Steam icon previews unavailable: {ex.Message}");
        }
    }

    public bool TryResolveAsset(string requestUri, out string path)
    {
        path = "";
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var uri) || uri.Host != "allyshell.asset") return false;
        return _assets.TryGetValue(uri.AbsolutePath.Trim('/'), out path!) && File.Exists(path);
    }

    public async Task<(byte[]? Data, int Status, string ContentType, string? ContentRange)> FetchOnlineStreamAsync(string requestUri, string? range)
    {
        var bufferingStarted=Stopwatch.GetTimestamp();
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var uri) || uri.Host != "allyshell.stream" || !_onlineStreams.TryGetValue(uri.AbsolutePath.Trim('/'), out var source)) return (null, 404, "text/plain", null);
        var token = uri.AbsolutePath.Trim('/');
        for (int attempt = 0; ; attempt++)
        {
            var result = source.ExpiresAt <= DateTimeOffset.UtcNow
                ? (Data: (byte[]?)null, Status: 410, ContentType: "text/plain", ContentRange: (string?)null)
                : await ReadAudioAsync(source, range, bufferingStarted);
            if (result.Status is not (401 or 403 or 404 or 410)) return result;

            // Other range requests may already have refreshed the same track.
            _onlineStreams.TryRemove(new KeyValuePair<string, OnlineStream>(token, source));
            if (_resolvedAudio.TryGetValue(source.MediaId, out var cached) &&
                _onlineStreams.TryGetValue(new Uri(cached.url).AbsolutePath.Trim('/'), out var current) && current == source)
                _onlineStreams.TryRemove(new Uri(cached.url).AbsolutePath.Trim('/'), out _);
            if (attempt != 0 || (!string.IsNullOrEmpty(range) && !range.StartsWith("bytes=0-", StringComparison.OrdinalIgnoreCase)))
                return result; // Never splice two encodings partway through a track.
            GameMusicLog($"Refreshing rejected audio stream status={result.Status}");
            var refreshed = await ResolveYtDlpAudioAsync(new JsonObject { ["mediaId"] = source.MediaId, ["retry"] = true });
            if (!_onlineStreams.TryGetValue(new Uri(refreshed.url).AbsolutePath.Trim('/'), out source)) return result;
            _onlineStreams[token] = source;
        }
    }

    private async Task<(byte[]? Data, int Status, string ContentType, string? ContentRange)> ReadAudioAsync(
        OnlineStream source, string? range, long bufferingStarted)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) }; using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
        foreach (var header in source.Headers) if (!header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        if (!string.IsNullOrWhiteSpace(range)) request.Headers.TryAddWithoutValidation("Range", range);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead); var status=(int)response.StatusCode; var contentType=response.Content.Headers.ContentType?.ToString()??source.ContentType; var contentRange=response.Content.Headers.ContentRange?.ToString();
        GameMusicLog($"Stream HTTP status={status} format={source.Format} mediaType={contentType}");
        if (!response.IsSuccessStatusCode && status != 206) return (null,status,contentType,contentRange);
        var data=await response.Content.ReadAsByteArrayAsync(); GameMusicLog($"Stream buffering completed bytes={data.Length} bufferingMs={Stopwatch.GetElapsedTime(bufferingStarted).TotalMilliseconds:F0}"); return (data,status,contentType,contentRange);
    }

    public async Task EmitAsync(string name, object? payload = null)
    {
        if (webView.CoreWebView2 is null) return;
        webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "event",
            name,
            payload
        }, JsonOptions));
        await Task.CompletedTask;
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? id = null;
        try
        {
            var request = JsonNode.Parse(e.WebMessageAsJson)?.AsObject()
                ?? throw new InvalidDataException("Invalid bridge request.");
            if (request["kind"]?.GetValue<string>() != "request") return;
            id = request["id"]?.GetValue<string>();
            var command = request["command"]?.GetValue<string>()
                ?? throw new InvalidDataException("Missing command.");
            if ((command is "steam_home" or "themes_p3t" or "import_p3t" or "open_themes_folder" or "open_p3t_assets" ||
                command.StartsWith("update_", StringComparison.Ordinal) || command.StartsWith("shortcut_", StringComparison.Ordinal)) &&
                new Uri(e.Source).GetLeftPart(UriPartial.Path) != "https://allyshell.local/index.html")
                throw new UnauthorizedAccessException();
            var result = await DispatchAsync(command, request["args"] as JsonObject ?? new JsonObject());
            Reply(id, true, result, null);
        }
        catch (Exception ex)
        {
            Reply(id, false, null, ex.Message);
        }
    }

    private async Task<object?> DispatchAsync(string command, JsonObject args)
    {
        switch (command)
        {
            case "steam_home":
                return await SteamHome.LoadAsync(args["apps"] as JsonArray);
            case "app_info":
                return new { name = "AllyShell", version = GitHubUpdates.Current.ToString(), contentRoot = AppContext.BaseDirectory,
                    armouryButtons = ArmouryButtons.Supported };
            case "update_check":
                _offeredUpdate = await GitHubUpdates.CheckAsync();
                return _offeredUpdate is null ? null : new { version = _offeredUpdate.Version.ToString(), size = _offeredUpdate.Size };
            case "update_install":
                if (_updateDownload != null || _offeredUpdate is not { } package ||
                    args["version"]?.GetValue<string>() != package.Version.ToString() || HomeAvailable)
                    throw new InvalidOperationException("Update unavailable.");
                using (var download = new CancellationTokenSource(TimeSpan.FromMinutes(15)))
                {
                    _updateDownload = download;
                    try
                    {
                        var progress = new Progress<long>(bytes => _ = EmitAsync("update-progress", bytes));
                        await UpdateInstaller.StartAsync(package, progress, download.Token);
                        ((MainWindow)window).AllowExit = true;
                        ShutdownApplication();
                    }
                    finally { _updateDownload = null; }
                }
                return null;
            case "update_cancel":
                _updateDownload?.Cancel();
                return null;
            case "page_alive":
                return true;
            case "battery_status":
                return BatteryStatus.Read();
            case "steam_microtrailer":
                return await SteamPreviewAsync(args["appId"]?.GetValue<string>());
            case "steam_preview_search":
                return await SteamMicrotrailers.SearchAsync(args["term"]?.GetValue<string>() ?? "", CancellationToken.None);
            case "content_writable":
                return new { ok = true, dir = Path.GetDirectoryName(_profilePath) };
            case "themes_p3t":
                var library = Ps3Themes;
                return await Task.Run(() => library.Scan());
            case "import_p3t":
                var picker = new OpenFileDialog
                {
                    Title = "PS3 temalarını içe aktar", Filter = "PS3 Themes (*.p3t)|*.p3t",
                    Multiselect = true, CheckFileExists = true
                };
                if (picker.ShowDialog(window) != true) return null;
                var files = picker.FileNames;
                var themes = Ps3Themes;
                return await Task.Run(() => themes.Scan(files));
            case "open_p3t_assets":
                Ps3Themes.OpenAssets(args["key"]?.GetValue<string>());
                return null;
            case "open_themes_folder":
                var themesFolder = Directory.CreateDirectory(AllyShellPaths.Themes);
                Process.Start(new ProcessStartInfo(themesFolder.FullName) { UseShellExecute = true })?.Dispose();
                return null;
            case "get_settings":
                return await LoadFrontendSettingsAsync();
            case "save_settings":
                await SaveFrontendSettingsAsync(args["settings"]);
                return null;
            case "gamepads_list":
                return (window as MainWindow)?.GetGamepads() ?? new { selectedId = "auto", devices = Array.Empty<object>() };
            case "gamepad_select":
                (window as MainWindow)?.SelectGamepad(args["id"]?.GetValue<string>());
                return (window as MainWindow)?.GetGamepads();
            case "list_users":
                return await LoadLocalProfileAsync();
            case "save_user":
                await SaveLocalProfileAsync(args["user"]);
                return null;
            case "set_active_user":
                return null;
            case "scan_library":
                return await ScanLibraryAsync();
            case "missing_games_list":
                return (await _library.LoadAsync()).Where(IsMissingManualGame)
                    .OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Target, x.IsHidden }).ToArray();
            case "game_exe_relink":
            case "missing_game_remove":
                return await UpdateMissingGameAsync(args, remove: command == "missing_game_remove");
            case "shortcut_video":
                return await ResolveShortcutVideoAsync(args["url"]?.GetValue<string>());
            case "shortcut_preview":
            {
                var json = args["json"]?.GetValue<string>() ?? "";
                if (args["fromClipboard"]?.GetValue<bool>() == true)
                {
                    if (!window.IsActive) throw new InvalidOperationException("Panodan yapıştırmak için AllyShell’e dön.");
                    try { json = Clipboard.GetText(); }
                    catch (System.Runtime.InteropServices.ExternalException)
                    { throw new InvalidOperationException("Pano okunamadı. Tekrar dene veya Ctrl+V kullan."); }
                }
                return await (_shortcutImport ??= new(_library)).PreviewAsync(json);
            }
            case "shortcut_import":
                if (_shortcutImport is null || !Guid.TryParse(args["token"]?.GetValue<string>(), out var token))
                    throw new InvalidDataException("Lütfen yeniden önizle.");
                return await _shortcutImport.ConfirmAsync(token);
            case "menu_items_list":
                return await ListMenuItemsAsync(args["includeBuiltinArt"]?.GetValue<bool>() == true);
            case "menu_item_save":
                return await SaveMenuItemAsync(args);
            case "menu_item_move":
                await _library.MoveMenuItemAsync(args["id"]?.GetValue<string>() ?? "", args["category"]?.GetValue<string>() ?? "");
                return new { ok = true };
            case "menu_item_delete":
                return await DeleteMenuItemAsync(args);
            case "menu_item_launch":
            case "open_web_app":
            case "launch_game":
                // WebView messages interleave at the first await, including the library read.
                if (_launchPending || _program != null || (window is MainWindow host && !host.CanLaunchFromShell))
                    return new { ok = false, error = "Başka bir uygulama etkin." };
                _launchPending = true;
                try
                {
                    if (command == "open_web_app") return OpenWebApp(args);
                    return command == "launch_game" ? await LaunchGameAsync(args) : await LaunchMenuItemAsync(args);
                }
                finally { _launchPending = false; }
            case "game_scrape":
                return await ScrapeGameAsync(args);
            case "game_art_steam":
                return StartScrapeJob();
            case "scrape_job_start":
                return StartScrapeJob();
            case "scrape_job_status":
                return _scrapeStatus;
            case "scrape_job_cancel":
                _scrapeCancellation?.Cancel(); return new { ok = true };
            case "game_media_set":
                return await SetGameMediaAsync(args);
            case "game_art_search":
                return await SearchGameArtworkAsync(args);
            case "game_launch_logo":
                return await LaunchLogoAsync(args);
            case "game_art_apply":
                return await ApplyGameArtworkAsync(args);
            case "game_flag_set":
                return await SetGameFlagAsync(args);
            case "game_art_reset":
                return await ResetGameArtworkAsync(args);
            case "game_music_search":
                return await SearchGameMusicAsync(args);
            case "game_music_resolve":
                GameMusicLog($"Handler entered command=game_music_resolve mediaId={args["mediaId"]?.GetValue<string>() ?? "missing"} executablePath={YtDlpPath} executableExists={File.Exists(YtDlpPath)} responseProperties=ok,url,mediaId,format,contentType");
                return await ResolveYtDlpAudioAsync(args);
            case "game_music_set":
                return await SetGameMusicAsync(args);
            case "game_music_remove":
                return await RemoveGameMusicAsync(args);
            case "music_scrape_start":
                return StartMusicScrapeJob(args);
            case "game_music_reset":
                return await ResetGameMusicAsync(args);
            case "steamgriddb_test":
                return await TestSteamGridDbAsync();
            case "rawg_test":
                return await TestRawgAsync();
            case "open_game_import":
                ((MainWindow)window).ShowGameImport();
                return null;
            case "system_action":
                RunSystemAction(args["action"]?.GetValue<string>() ?? "");
                return null;
            case "youtube_open":
                ((MainWindow)window).OpenYouTube();
                return null;
            case "youtube_search":
                ((MainWindow)window).FinishYouTubeSearch(args["query"]?.GetValue<string>());
                return null;
            case "show_touch_keyboard":
                return ShowTouchKeyboard();
            case "pick_file":
                return PickFile(args);
            case "pick_folder":
                return PickFolder(args);
            case "log_write":
                await WriteLogAsync(args);
                return null;
            case "set_autostart":
                App.SetAutoStart(args["enable"]?.GetValue<bool>() == true);
                return null;
            case "set_fullscreen":
                window.WindowState = args["fullscreen"]?.GetValue<bool>() == false
                    ? WindowState.Normal
                    : WindowState.Maximized;
                return null;
            case "quit_app":
                ShutdownApplication();
                return null;
            default:
                throw new UnauthorizedAccessException($"Bridge command is not allowed: {command}");
        }
    }

    private void ApplyInputSettings(JsonNode? input)
    {
        if (window is not MainWindow main) return;
        main.SelectGamepad(input?["controllerId"]?.GetValue<string>());
        main.GuideHomeEnabled = input?["guideHome"]?.GetValue<bool>() ?? true;
    }

    private async Task<JsonNode> LoadFrontendSettingsAsync()
    {
        try
        {
            var settings = JsonNode.Parse(await File.ReadAllTextAsync(_settingsPath))!;
            var root = settings.AsObject();
            XmbStatus.ApplyFormats(root["behavior"]);
            ApplyInputSettings(root["input"]);
            (window as MainWindow)?.ApplyTraySettings(root);
            if (root["behavior"] is JsonObject startup) startup["autostart"] = App.AutoStartEnabled;
            ApplySecretMask(root);
            if (root["singleBootAudioMigrated"]?.GetValue<bool>() != true)
            {
                if (root["behavior"] is JsonObject behavior) behavior["startupSound"] = false;
                root["singleBootAudioMigrated"] = true;
                await SaveJsonAsync(_settingsPath, root, _settingsGate);
            }
            return settings;
        }
        catch
        {
            var settings = new JsonObject
            {
                ["libraryPaths"] = new JsonArray(), ["musicPaths"] = new JsonArray(),
                ["photoPaths"] = new JsonArray(), ["videoPaths"] = new JsonArray(),
                ["mediaMode"] = "app", ["mediaFolders"] = new JsonObject(),
                ["gameMode"] = "app", ["gameSources"] = new JsonArray(),
                ["behavior"] = new JsonObject
                {
                    ["fullscreen"] = true, ["autostart"] = App.AutoStartEnabled, ["bootAnimation"] = true,
                    ["startupSound"] = true, ["bootSound"] = "coldboot",
                    ["keyboardMode"] = "disabled", ["virtualKeyboard"] = false,
                    ["volume"] = 100, ["musicVolume"] = 100, ["sfxVolume"] = 100
                },
                ["input"] = new JsonObject
                {
                    ["controller"] = true, ["controllerId"] = "auto", ["guideHome"] = true, ["keyboard"] = true, ["mouse"] = true, ["deadzone"] = 0.5
                },
                ["singleBootAudioMigrated"] = true,
                ["graphics"] = new JsonObject
                {
                    ["waveStyle"] = "A", ["originalWave"] = "failed",
                    ["reason"] = "Firmware resources are not installed"
                }
            };
            await SaveJsonAsync(_settingsPath, settings, _settingsGate);
            ApplySecretMask(settings);
            return settings;
        }
    }

    private async Task SaveFrontendSettingsAsync(JsonNode? data)
    {
        if (data is not JsonObject root) throw new InvalidDataException("Settings payload is missing.");
        XmbStatus.ApplyFormats(root["behavior"]);
        ApplyInputSettings(root["input"]);
        (window as MainWindow)?.ApplyTraySettings(root);
        if (root["scrape"] is JsonObject scrape)
        {
            var key = scrape["sgdbKey"]?.GetValue<string>() ?? scrape["steamGridDbPassword"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrWhiteSpace(key) && key != SecretMask) _steamGridDb.SetApiKey(key);
            var masked = string.IsNullOrWhiteSpace(DpapiSecretStore.Load(AllyShellPaths.SecretFile)) ? "" : SecretMask;
            scrape["sgdbKey"] = masked;
            scrape["steamGridDbPassword"] = masked;
            SaveProviderSecret(scrape, "rawgKey", AllyShellPaths.RawgSecretFile);
            SaveProviderSecret(scrape, "tgdbKey", AllyShellPaths.TheGamesDbSecretFile);
            SaveProviderSecret(scrape, "youtubeKey", AllyShellPaths.YouTubeSecretFile);
        }
        await SaveJsonAsync(_settingsPath, root, _settingsGate);
        Debug.WriteLine($"Settings saved: {_settingsPath}");
    }

    private static void ApplySecretMask(JsonObject root)
    {
        var scrape = root["scrape"] as JsonObject ?? new JsonObject();
        root["scrape"] = scrape;
        var masked = string.IsNullOrWhiteSpace(DpapiSecretStore.Load(AllyShellPaths.SecretFile)) ? "" : SecretMask;
        scrape["sgdbKey"] = masked;
        scrape["steamGridDbPassword"] = masked;
        scrape["rawgKey"] = MaskFor(AllyShellPaths.RawgSecretFile);
        scrape["tgdbKey"] = MaskFor(AllyShellPaths.TheGamesDbSecretFile);
        scrape["youtubeKey"] = MaskFor(AllyShellPaths.YouTubeSecretFile);
    }

    private static string MaskFor(string path) => string.IsNullOrWhiteSpace(DpapiSecretStore.Load(path)) ? "" : SecretMask;
    private static void SaveProviderSecret(JsonObject scrape, string key, string path)
    {
        var value = scrape[key]?.GetValue<string>() ?? "";
        if (!string.IsNullOrWhiteSpace(value) && value != SecretMask) { AllyShellPaths.EnsureCreated(); DpapiSecretStore.Save(path, value.Trim()); }
        scrape[key] = MaskFor(path);
    }

    private async Task<object> TestSteamGridDbAsync()
    {
        if (string.IsNullOrWhiteSpace(DpapiSecretStore.Load(AllyShellPaths.SecretFile)))
            throw new InvalidOperationException("SteamGridDB API key is missing.");
        if (!await _steamGridDb.TestAsync())
            throw new InvalidOperationException("SteamGridDB rejected the API key or the connection failed.");
        return new { ok = true, message = "SteamGridDB connection succeeded." };
    }

    private static async Task<object> TestRawgAsync()
    {
        var key = DpapiSecretStore.Load(AllyShellPaths.RawgSecretFile);
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("RAWG API key is missing.");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var response = await client.GetAsync($"https://api.rawg.io/api/platforms?key={Uri.EscapeDataString(key.Trim())}&page_size=1");
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"RAWG connection failed: HTTP {(int)response.StatusCode} {response.StatusCode}.");
        return new { ok = true, message = "RAWG connection succeeded." };
    }

    private static async Task SaveJsonAsync(string path, JsonNode? data, SemaphoreSlim gate)
    {
        if (data is null) return;
        await gate.WaitAsync();
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(temp, data.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            gate.Release();
        }
    }

    private async Task<object> LoadLocalProfileAsync()
    {
        JsonNode profile;
        try { profile = JsonNode.Parse(await File.ReadAllTextAsync(_profilePath))!; }
        catch
        {
            profile = new JsonObject
            {
                ["id"] = "windows-local",
                ["name"] = Environment.UserName,
                ["avatar"] = "stock:sphere_teal",
                ["autoLogin"] = true,
                ["soundEnabled"] = true,
                ["musicEnabled"] = true,
                ["theme"] = new JsonObject
                {
                    ["backgroundColor"] = "auto", ["waveColor"] = "auto",
                    ["wavesEnabled"] = true, ["dotColor"] = "auto",
                    ["dotsEnabled"] = true, ["iconColor"] = "auto"
                }
            };
            await SaveLocalProfileAsync(profile);
        }
        var profileObject = profile.AsObject();
        if (profileObject["keyboardPreferenceMigrated"]?.GetValue<bool>() != true)
        {
            var copy = profileObject["settingsCopy"] as JsonObject;
            var behavior = copy?["behavior"] as JsonObject;
            if (behavior is not null)
            {
                behavior["keyboardMode"] = "disabled";
                behavior["virtualKeyboard"] = false;
            }
            profileObject["keyboardPreferenceMigrated"] = true;
            await SaveLocalProfileAsync(profileObject);
        }
        return new { users = new[] { profile }, active = "windows-local" };
    }

    private async Task SaveLocalProfileAsync(JsonNode? profile)
    {
        if (profile is null) return;
        await _profileGate.WaitAsync();
        var temp = _profilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_profilePath)!);
            await File.WriteAllTextAsync(temp, profile.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _profilePath, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            _profileGate.Release();
        }
    }

    private async Task<string?> SteamPreviewAsync(string? id)
    {
        _previewRequest?.Cancel();
        if (!_previewHostMapped || !uint.TryParse(id, out var appId) || appId == 0) return null;
        using var request = new CancellationTokenSource();
        _previewRequest = request;
        try
        {
            var file = await _previews.GetAsync(appId, request.Token);
            if (file == null || request.IsCancellationRequested) return null;
            return $"https://allyshell.previews/{appId}.webm";
        }
        catch (OperationCanceledException) { return null; }
        finally { if (_previewRequest == request) _previewRequest = null; }
    }

    private async Task<object[]> ScanLibraryAsync()
    {
        var entries = await _library.LoadAsync();
        if (MigrateLegacyMusic(entries)) await _library.SaveAsync(entries);
        var playtime = (await AtomicJsonStore.LoadAsync(AllyShellPaths.PlaytimeFile, () => new List<PlaytimeRecord>())).Where(x => !string.IsNullOrWhiteSpace(x.EntryId)).GroupBy(x => x.EntryId, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.OrderByDescending(v => v.LastPlayed).First(), StringComparer.OrdinalIgnoreCase);
        var saved = entries.Where(x => !string.IsNullOrWhiteSpace(x.Id)).GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.Last(), StringComparer.OrdinalIgnoreCase);
        var steamGames = SteamGameDiscovery.Discover().ToArray();
        var steamIds = steamGames.Select(x => x.AppId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var discovered = steamGames.Where(game => !saved.TryGetValue(game.AppId, out var stored) || !stored.IsHidden).Select(game =>
    { saved.TryGetValue(game.AppId, out var entry); playtime.TryGetValue(game.AppId, out var played); var suppress = entry?.SuppressAutomaticArtwork == true;
      var logo = entry?.Artwork.Logo.Path ?? PreferredArtwork(game.AppId, "logo", suppress ? null : game.LogoPath);
      return new
    {
        id = "steam-" + game.AppId, libraryId = game.AppId,
        folder = game.InstallDirectory,
        title = game.Name,
        created = Directory.Exists(game.InstallDirectory) ? Directory.GetCreationTime(game.InstallDirectory).ToString("yyyy-MM-dd HH:mm") : "",
        size = "", version = "", starts = "", isDisc = false, console = GamePlatform(entry), titleId = "",
        launch = $"steam://rungameid/{game.AppId}",
        steamAppId = game.AppId,
        args = Array.Empty<string>(),
        icon = AssetUri(PreferredArtwork(game.AppId, "grid", suppress ? null : game.CoverPath)),
        background = AssetUri(PreferredArtwork(game.AppId, "hero", suppress ? null : game.BackgroundPath)),
        logo = ArtworkUri(logo), allowAutoLogo = !suppress,
        preview = AssetUri(entry?.Artwork.PreviewVideo.Path), music = MusicPlaybackUri(entry), musicFallback = LocalMusicFallbackUri(entry), musicProvider = entry?.MusicProvider, musicMediaId = entry?.MusicMediaId, musicTitle = entry?.MusicTrackTitle, trophy = (string?)null,
        copy = 0, artStamp = ArtworkTimestamp(game.CoverPath) + "|" + ArtworkTimestamp(logo)
        , isFavorite = entry?.IsFavorite == true, isPinned = entry?.IsPinned == true,
        lastPlayedAt = played?.LastPlayed, totalSeconds = played?.TotalSeconds ?? 0
    }; }).Cast<object>();
        // A Steam record stores preferences across uninstalls. Only discovery
        // can put its game back in the launch list.
        var manual = entries.Where(x => !x.IsHidden && IsGameCategory(x.Category) &&
                !steamIds.Contains(x.Id) && (SteamGameDiscovery.LinkedAppId(x) is not { } linkedId ||
                    (x.Source == "InternetShortcut" && !steamIds.Contains(linkedId))) && !x.IsGameExecutableMissing())
            .Select(entry => { playtime.TryGetValue(entry.Id, out var played); return (object)new
            {
                id = "manual-" + entry.Id, libraryId = entry.Id, folder = entry.Id, title = entry.Name,
                created = "", size = "", version = "", starts = "", isDisc = false,
                console = GamePlatform(entry), titleId = "", launch = entry.Target,
                shellActivation = entry.UsesShellActivation(),
                steamAppId = entry.SteamAppId, args = SplitArguments(entry.Arguments),
                icon = ShortcutIcon(entry), background = ArtworkUri(entry.Artwork.Hero.Path),
                logo = ArtworkUri(entry.Artwork.Logo.Path), allowAutoLogo = !entry.SuppressAutomaticArtwork,
                preview = ArtworkUri(entry.Artwork.PreviewVideo.Path),
                music = MusicPlaybackUri(entry), musicFallback = LocalMusicFallbackUri(entry), musicProvider = entry.MusicProvider, musicMediaId = entry.MusicMediaId, musicTitle = entry.MusicTrackTitle, trophy = (string?)null, copy = 0,
                artStamp = ArtworkStamp(entry), isFavorite = entry.IsFavorite, isPinned = entry.IsPinned,
                lastPlayedAt = played?.LastPlayed, totalSeconds = played?.TotalSeconds ?? 0
            }; });
        return discovered.Concat(manual).ToArray();
    }

    private static string GamePlatform(LibraryEntry? entry) => entry?.Platform?.Trim() is { Length: > 0 } platform ? platform : "PC";
    private static bool IsGameCategory(string? category) => string.Equals(category, "game", StringComparison.OrdinalIgnoreCase) || string.Equals(category, "games", StringComparison.OrdinalIgnoreCase);
    private static string[] SplitArguments(string? arguments) => string.IsNullOrWhiteSpace(arguments) ? [] : [arguments];
    private static string ArtworkTimestamp(string? path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString() : "";
    private static string ArtworkStamp(LibraryEntry entry) => string.Join('|', new[] { entry.Artwork.Icon.Path, entry.Artwork.Cover.Path, entry.Artwork.Hero.Path, entry.Artwork.Logo.Path }.Select(ArtworkTimestamp));

    private static bool IsMissingManualGame(LibraryEntry entry) =>
        entry.IsGameExecutableMissing() && SteamGameDiscovery.LinkedAppId(entry) is null;

    private async Task<object> UpdateMissingGameAsync(JsonObject args, bool remove)
    {
        var id = args["id"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidDataException("Missing game ID.");
        if (_scrapeCancellation is not null)
            throw new InvalidOperationException("Wait for scraping to finish before editing missing games.");

        // Load after the picker closes. The menu only has a subset of the saved fields.
        var entries = await _library.LoadAsync();
        var entry = entries.SingleOrDefault(x => x.Id == id);
        if (entry is null || !IsMissingManualGame(entry) || entry.Target != args["previousTarget"]?.GetValue<string>())
            throw new InvalidOperationException("This game has changed. Reopen Missing Games to refresh the list.");

        if (remove)
        {
            entries.Remove(entry);
            await _library.SaveAsync(entries);
            return new { ok = true };
        }

        var target = args["target"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathFullyQualified(target) ||
            !string.Equals(Path.GetExtension(target), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
            throw new InvalidDataException("Select an existing .exe file.");
        var oldTarget = Environment.ExpandEnvironmentVariables(entry.Target?.Trim().Trim('"') ?? "");
        var working = Environment.ExpandEnvironmentVariables(entry.WorkingDirectory?.Trim().Trim('"') ?? "");
        // Keep an explicitly configured working directory if it is still usable.
        if (!Directory.Exists(working) || !Path.IsPathFullyQualified(oldTarget) ||
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(working)), Path.GetDirectoryName(oldTarget), StringComparison.OrdinalIgnoreCase))
            entry.WorkingDirectory = Path.GetDirectoryName(target);
        entry.Target = target;
        await _library.SaveAsync(entries);
        return new { ok = true, entry.IsHidden };
    }

    // Built-in actions have no launch target. Keep their media independent of their column.
    private static LibraryEntry? BuiltinArtEntry(string id)
    {
        var name = id switch
        {
            "builtin-youtube" => "YouTube", "builtin-lantern" => "LANtern",
            "builtin-inet_browser" => "Internet Browser", "builtin-inet_search" => "Internet Search",
            _ => null
        };
        return name == null ? null : new LibraryEntry { Id = id, Name = name, Category = "builtin-art", IsHidden = true };
    }

    private async Task<object[]> ListMenuItemsAsync(bool includeBuiltinArt)
    {
        var entries = await _library.LoadAsync();
        return entries.Where(x => includeBuiltinArt || x.Category != "builtin-art")
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name).Select(x => new
        {
            x.Id, x.Name, x.Description, x.Category, kind = x.Kind.ToString(), x.Target,
            x.Source, x.Platform, x.ReleaseDate, x.Developer, x.ArtworkSearchName,
            x.Arguments, x.WorkingDirectory, x.Browser, x.Fullscreen, x.ReturnBehavior,
            launchBehavior = x.LaunchBehavior.ToString(), x.IsFavorite, x.IsHidden, x.SortOrder,
            icon = ShortcutIcon(x), background = ArtworkUri(x.Artwork.Hero.Path), logo = ArtworkUri(x.Artwork.Logo.Path),
            assignedIcon = ArtworkUri(x.Artwork.Icon.Path), cover = ArtworkUri(x.Artwork.Cover.Path),
            vertical = ArtworkUri(x.Artwork.VerticalCover.Path),
            preview = ArtworkUri(x.Artwork.PreviewVideo.Path),
            music = MusicPlaybackUri(x), musicFallback = LocalMusicFallbackUri(x), x.MusicProvider, x.MusicMediaId
        }).Cast<object>().ToArray();
    }

    private async Task<object> SaveMenuItemAsync(JsonObject args)
    {
        var node = args["item"] ?? throw new InvalidDataException("Menu item is missing.");
        var item = node.Deserialize<LibraryEntry>(JsonOptions) ?? throw new InvalidDataException("Menu item is invalid.");
        item.Name = item.Name.Trim(); item.Target = item.Target.Trim();
        if (item.Name.Length == 0 || item.Target.Length == 0) throw new InvalidDataException("Name and target are required.");
        if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
        var entries = await _library.LoadAsync();
        var index = entries.FindIndex(x => x.Id == item.Id);
        if (args["requireExisting"]?.GetValue<bool>() == true)
        {
            if (index < 0) throw new InvalidOperationException("Kısayol artık kitaplıkta yok.");
            // The options editor only owns these fields. Keep the latest artwork, pins and process bindings.
            var saved = entries[index];
            saved.Name = item.Name;
            saved.Description = item.Description;
            saved.Kind = item.Kind;
            saved.Category = item.Category;
            saved.Platform = item.Platform;
            saved.Source = item.Source;
            saved.Target = item.Target;
            saved.Arguments = item.Arguments;
            saved.WorkingDirectory = item.WorkingDirectory;
            saved.Browser = item.Browser;
            saved.Fullscreen = item.Fullscreen;
            saved.LaunchBehavior = item.LaunchBehavior;
            saved.ReturnBehavior = item.ReturnBehavior;
        }
        else if (index >= 0)
        {
            // The menu draft contains only playback URLs, not the saved media assignment.
            var old = entries[index];
            item.Artwork = old.Artwork;
            item.MusicProvider = old.MusicProvider;
            item.MusicMediaId = old.MusicMediaId;
            item.MusicSourceType = old.MusicSourceType;
            item.MusicSourceUrl = old.MusicSourceUrl;
            item.LocalAudioPath = old.LocalAudioPath;
            item.MusicTrackTitle = old.MusicTrackTitle;
            item.MusicSearchQuery = old.MusicSearchQuery;
            item.IsManualMusicAssignment = old.IsManualMusicAssignment;
            item.ThemeMusicProvider = old.ThemeMusicProvider;
            item.ThemeMusicUrl = old.ThemeMusicUrl;
            item.ThemeMusicIsManual = old.ThemeMusicIsManual;
            entries[index] = item;
        }
        else entries.Add(item);
        await _library.SaveAsync(entries);
        return new { ok = true, id = item.Id };
    }

    private async Task<object> DeleteMenuItemAsync(JsonObject args)
    {
        var id = args["id"]?.GetValue<string>() ?? "";
        var entries = await _library.LoadAsync();
        var removed = entries.RemoveAll(x => x.Id == id) > 0;
        if (removed) await _library.SaveAsync(entries);
        return new { ok = removed };
    }

    private async Task<object> LaunchMenuItemAsync(JsonObject args)
    {
        var id = args["id"]?.GetValue<string>() ?? "";
        var item = (await _library.LoadAsync()).FirstOrDefault(x => x.Id == id) ?? throw new InvalidOperationException("Menu item was not found.");
        if (item.Kind is ShortcutKind.WebUrl or ShortcutKind.ChromeApp)
            return OpenWebApp(new JsonObject { ["url"] = item.Target });
        if (item.Target.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) && SteamGameDiscovery.LinkedAppId(item) != null)
            return StartGame(item);
        if (!IsGameCategory(item.Category) || item.UsesShellActivation()) return StartProgram(item);
        return StartGame(item);
    }

    private static string? PreferredArtwork(string entryId, string slot, string? fallback)
    {
        var manualFolder = Path.Combine(AllyShellPaths.CustomArtwork, entryId);
        var manual = Directory.Exists(manualFolder)
            ? Directory.EnumerateFiles(manualFolder, slot + ".*", SearchOption.TopDirectoryOnly).FirstOrDefault()
            : null;
        var folder = Path.Combine(AllyShellPaths.SteamGridDbArtwork, entryId);
        var selected = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, slot + ".*", SearchOption.TopDirectoryOnly).FirstOrDefault()
            : null;
        var rawgFolder = Path.Combine(AllyShellPaths.RawgArtwork, entryId);
        var rawg = Directory.Exists(rawgFolder) ? Directory.EnumerateFiles(rawgFolder, slot + ".*", SearchOption.TopDirectoryOnly).FirstOrDefault() : null;
        return manual ?? selected ?? rawg ?? fallback;
    }

    private async Task<object> SetGameMediaAsync(JsonObject args)
    {
        var folder = args["folder"]?.GetValue<string>() ?? "";
        var kind = args["kind"]?.GetValue<string>() ?? "";
        var source = args["path"]?.GetValue<string>();
        var steam = SteamGameDiscovery.Discover().FirstOrDefault(x => string.Equals(x.InstallDirectory, folder, StringComparison.OrdinalIgnoreCase));
        var id = steam?.AppId ?? folder;
        var entries = await _library.LoadAsync();
        var entry = entries.FirstOrDefault(x => x.Id == id);
        if (entry is null) { entry = BuiltinArtEntry(id) ?? new LibraryEntry { Id = id, Name = steam?.Name ?? Path.GetFileName(folder), Category = "game", Target = steam is null ? folder : $"steam://rungameid/{steam.AppId}", Kind = steam is null ? ShortcutKind.Exe : ShortcutKind.Uri }; entries.Add(entry); }
        var slot = kind switch { "icon" => entry.Artwork.Icon, "cover" or "grid" => entry.Artwork.Cover, "vertical" => entry.Artwork.VerticalCover, "background" or "hero" => entry.Artwork.Hero, "logo" => entry.Artwork.Logo, "preview" => entry.Artwork.PreviewVideo, "music" => entry.Artwork.BackgroundMusic, _ => throw new InvalidDataException("Unsupported artwork slot.") };
        if (string.IsNullOrWhiteSpace(source)) { slot.Path = null; slot.Source = ArtworkSource.None; }
        else { var fileSlot = kind switch { "background" => "hero", "cover" => "grid", _ => kind }; slot.Path = await _library.ImportArtworkAsync(id, source, fileSlot); slot.Source = ArtworkSource.Manual; if (kind == "music") { entry.MusicSourceType = MusicSourceType.LocalAudioFile; entry.LocalAudioPath = slot.Path; entry.MusicProvider = "Local"; entry.MusicSourceUrl = null; entry.MusicMediaId = null; entry.MusicTrackTitle = Path.GetFileName(slot.Path); entry.IsManualMusicAssignment = true; entry.ThemeMusicIsManual = true; } }
        await _library.SaveAsync(entries);
        return new { ok = true, path = AssetUri(slot.Path) };
    }

    // A launch lookup is read-only. Never replace selected artwork or guess
    // from the first fuzzy search result for a manually imported game.
    private async Task<string?> LaunchLogoAsync(JsonObject args)
    {
        var title = args["title"]?.GetValue<string>()?.Trim();
        var appId = args["appId"]?.GetValue<string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            SteamGridDbGame? match;
            if (uint.TryParse(appId, out var id) && id > 0)
                match = await _steamGridDb.ResolveSteamAppAsync(id.ToString(), timeout.Token);
            else if (!string.IsNullOrEmpty(title) && !Path.IsPathRooted(title) && !title.Contains("://"))
                match = (await _steamGridDb.SearchAsync(title, timeout.Token))
                    .FirstOrDefault(x => string.Equals(x.Name, title, StringComparison.OrdinalIgnoreCase));
            else return null;
            if (match == null) return null;
            var logos = await _steamGridDb.GetArtworkAsync(match.Id, SteamGridDbArtworkType.Logo, timeout.Token);
            return logos.FirstOrDefault(x => Uri.TryCreate(x.Url, UriKind.Absolute, out var url) &&
                url.Scheme == Uri.UriSchemeHttps && url.Host.EndsWith(".steamgriddb.com", StringComparison.OrdinalIgnoreCase))?.Url;
        }
        catch (Exception ex) when (ex is SteamGridDbException or HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    private async Task<object[]> SearchGameArtworkAsync(JsonObject args)
    {
        var folder = args["folder"]?.GetValue<string>() ?? "";
        var kind = args["kind"]?.GetValue<string>() ?? "grid";
        var searchTerm = args["searchTerm"]?.GetValue<string>()?.Trim() ?? "";
        var game = SteamGameDiscovery.Discover().FirstOrDefault(x => string.Equals(x.InstallDirectory, folder, StringComparison.OrdinalIgnoreCase));
        SteamGridDbGame? match = game is not null ? await _steamGridDb.ResolveSteamAppAsync(game.AppId) : null;
        if (match is null && long.TryParse(searchTerm, out _)) match = await _steamGridDb.ResolveSteamAppAsync(searchTerm);
        if (match is null && searchTerm.Length > 0) match = (await _steamGridDb.SearchAsync(searchTerm)).FirstOrDefault();
        if (match is null) throw new InvalidOperationException("SteamGridDB game was not found. Try a different game name or Steam AppID.");
        var entryId = game?.AppId ?? folder;
        if (string.IsNullOrWhiteSpace(entryId)) entryId = "manual-" + match.Id;
        var type = kind switch { "background" => SteamGridDbArtworkType.Hero, "logo" => SteamGridDbArtworkType.Logo, "icon" => SteamGridDbArtworkType.Icon, _ => SteamGridDbArtworkType.Grid };
        var artwork = await _steamGridDb.GetArtworkAsync(match.Id, type);
        foreach (var art in artwork) { _artworkResults[art.Id] = art; _artworkTargets[art.Id] = entryId; }
        return artwork.Select(x => new { id = x.Id, thumb = x.Thumb, url = x.Url, x.Width, x.Height, type = type.ToString() }).Cast<object>().ToArray();
    }

    private async Task<object> ApplyGameArtworkAsync(JsonObject args)
    {
        var folder = args["folder"]?.GetValue<string>() ?? "";
        var kind = args["kind"]?.GetValue<string>() ?? "grid";
        var artworkId = args["artworkId"]?.GetValue<long>() ?? 0;
        if (!_artworkResults.TryGetValue(artworkId, out var artwork)) throw new InvalidOperationException("Artwork selection expired. Search again.");
        var game = SteamGameDiscovery.Discover().FirstOrDefault(x => string.Equals(x.InstallDirectory, folder, StringComparison.OrdinalIgnoreCase));
        var entryId = game?.AppId ?? (_artworkTargets.TryGetValue(artworkId, out var target) ? target : folder);
        if (string.IsNullOrWhiteSpace(entryId)) throw new InvalidOperationException("Artwork target was not found.");
        var type = kind switch { "background" => SteamGridDbArtworkType.Hero, "logo" => SteamGridDbArtworkType.Logo, "icon" => SteamGridDbArtworkType.Icon, _ => SteamGridDbArtworkType.Grid };
        var path = await _steamGridDb.DownloadAsync(artwork, entryId, type, vertical: kind == "vertical");
        var entries = await _library.LoadAsync(); var entry = entries.FirstOrDefault(x => x.Id == entryId);
        if (entry is null && BuiltinArtEntry(entryId) is { } builtin)
        {
            entry = builtin;
            entries.Add(entry);
        }
        if (entry is not null) { var slot = kind switch { "background" => entry.Artwork.Hero, "logo" => entry.Artwork.Logo, "icon" => entry.Artwork.Icon, "vertical" => entry.Artwork.VerticalCover, _ => entry.Artwork.Cover }; slot.Path = path; slot.Source = ArtworkSource.SteamGridDbSelected; await _library.SaveAsync(entries); }
        return new { ok = true, path = AssetUri(path) };
    }

    private async Task<object> SetGameFlagAsync(JsonObject args)
    {
        var folder = args["folder"]?.GetValue<string>() ?? ""; var flag = args["flag"]?.GetValue<string>() ?? "";
        var id = args["libraryId"]?.GetValue<string>() ?? folder;
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidDataException("Missing game ID.");
        if (flag == "hidden" && _scrapeCancellation is { IsCancellationRequested: false })
            throw new InvalidOperationException("Wait for scraping to finish before changing game visibility.");
        var entries = await _library.LoadAsync();
        var entry = entries.LastOrDefault(x => IsGameCategory(x.Category) && string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            var game = SteamGameDiscovery.Discover().FirstOrDefault(x => x.AppId == id ||
                (!string.IsNullOrEmpty(folder) && string.Equals(x.InstallDirectory, folder, StringComparison.OrdinalIgnoreCase)))
                ?? throw new InvalidOperationException("Game was not found.");
            entry = entries.LastOrDefault(x => x.Id == game.AppId);
            if (entry is null)
            {
                entry = new LibraryEntry { Id = game.AppId, SteamAppId = game.AppId, Name = game.Name,
                    Category = "game", Kind = ShortcutKind.Uri, Target = $"steam://rungameid/{game.AppId}" };
                entries.Add(entry);
            }
        }
        switch (flag)
        {
            case "hidden": entry.IsHidden = args["hidden"]?.GetValue<bool>() ?? throw new InvalidDataException("Missing visibility."); break;
            case "favorite": entry.IsFavorite = !entry.IsFavorite; break;
            case "pin": entry.IsPinned = !entry.IsPinned; break;
            default: throw new InvalidDataException("Unsupported game flag.");
        }
        await _library.SaveAsync(entries);
        return new { ok = true, entry.IsFavorite, entry.IsPinned, entry.IsHidden };
    }

    private async Task<object> ResetGameArtworkAsync(JsonObject args)
    {
        if (_scrapeCancellation is { IsCancellationRequested: false }) throw new InvalidOperationException("Cancel the active scraping job before resetting artwork.");
        var scope = args["scope"]?.GetValue<string>() ?? "automatic"; var folder = args["folder"]?.GetValue<string>();
        var steam = string.IsNullOrWhiteSpace(folder) ? null : SteamGameDiscovery.Discover().FirstOrDefault(x => string.Equals(x.InstallDirectory, folder, StringComparison.OrdinalIgnoreCase));
        var onlyId = steam?.AppId ?? (string.IsNullOrWhiteSpace(folder) ? null : folder);
        var entries = await _library.LoadAsync();
        foreach (var discovered in SteamGameDiscovery.Discover().Where(x => onlyId is null || x.AppId == onlyId))
            if (!entries.Any(x => x.Id == discovered.AppId)) entries.Add(new LibraryEntry { Id = discovered.AppId, Name = discovered.Name, Category = "game", Kind = ShortcutKind.Uri, Target = $"steam://rungameid/{discovered.AppId}", SteamAppId = discovered.AppId });
        var managedFiles = new List<string>();
        foreach (var entry in entries.Where(x => onlyId is null || x.Id == onlyId))
        {
            entry.SuppressAutomaticArtwork = true;
            foreach (var slot in new[] { entry.Artwork.Icon, entry.Artwork.Cover, entry.Artwork.VerticalCover, entry.Artwork.Hero, entry.Artwork.Logo, entry.Artwork.PreviewVideo, entry.Artwork.BackgroundMusic })
                if (scope == "all" || slot.Source is ArtworkSource.SteamGridDbAutomatic or ArtworkSource.SteamLocal or ArtworkSource.SteamOfficial or ArtworkSource.Fallback) { if (!string.IsNullOrWhiteSpace(slot.Path)) managedFiles.Add(slot.Path); slot.Path = null; slot.Source = ArtworkSource.None; }
        }
        await _library.SaveAsync(entries);
        foreach (var path in managedFiles.Distinct(StringComparer.OrdinalIgnoreCase)) try { if (File.Exists(path)) File.Delete(path); } catch { }
        var protectedPaths = scope == "all" ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : entries.SelectMany(x => new[] { x.Artwork.Icon, x.Artwork.Cover, x.Artwork.VerticalCover, x.Artwork.Hero, x.Artwork.Logo, x.Artwork.PreviewVideo, x.Artwork.BackgroundMusic }).Where(x => (x.Source is ArtworkSource.Manual or ArtworkSource.SteamGridDbSelected) && !string.IsNullOrWhiteSpace(x.Path)).Select(x => Path.GetFullPath(x.Path!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roots = scope == "all" ? new[] { AllyShellPaths.SteamGridDbArtwork, AllyShellPaths.RawgArtwork, AllyShellPaths.CustomArtwork } : new[] { AllyShellPaths.SteamGridDbArtwork, AllyShellPaths.RawgArtwork };
        foreach (var root in roots) { var searchRoot = onlyId is null ? root : Path.Combine(root, onlyId); if (Directory.Exists(searchRoot)) foreach (var file in Directory.EnumerateFiles(searchRoot, "*", SearchOption.AllDirectories).ToArray()) try { if (!protectedPaths.Contains(Path.GetFullPath(file))) File.Delete(file); } catch { } }
        if (Directory.Exists(AllyShellPaths.ThumbnailCache)) foreach (var file in Directory.EnumerateFiles(AllyShellPaths.ThumbnailCache, "*", SearchOption.AllDirectories).ToArray()) try { File.Delete(file); } catch { }
        _assets.Clear(); return new { ok = true };
    }

    private async Task<LibraryEntry> ResolveMusicEntryAsync(string folder)
    {
        var entries = await _library.LoadAsync(); var steam = SteamGameDiscovery.Discover().FirstOrDefault(x => string.Equals(x.InstallDirectory, folder, StringComparison.OrdinalIgnoreCase));
        var id = steam?.AppId ?? folder; var entry = entries.FirstOrDefault(x => x.Id == id);
        if (entry is null) { entry = new LibraryEntry { Id=id, Name=steam?.Name ?? id, Category="game", Kind=steam is null ? ShortcutKind.Exe : ShortcutKind.Uri, Target=steam is null ? "" : $"steam://rungameid/{id}", SteamAppId=steam?.AppId }; entries.Add(entry); await _library.SaveAsync(entries); }
        return entry;
    }

    private async Task<object[]> SearchGameMusicAsync(JsonObject args)
    {
        var term = args["term"]?.GetValue<string>()?.Trim() ?? ""; if (term.Length == 0) throw new InvalidDataException("Music search term is required.");
        return await SearchYtDlpResultsAsync(term, args["fallbackTerms"] as JsonArray, CancellationToken.None);
    }

    private static string YtDlpPath => Path.Combine(AppContext.BaseDirectory, "tools", "yt-dlp.exe");
    private async Task<string?> ResolveShortcutVideoAsync(string? url)
    {
        _shortcutVideo?.Cancel();
        if (ShortcutMedia.YouTubeId(url) is not { } id || !File.Exists(YtDlpPath)) return null;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        _shortcutVideo = request;
        try
        {
            var info = new ProcessStartInfo(YtDlpPath)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "--ignore-config", "--no-playlist", "--no-warnings", "--get-url",
                    "--socket-timeout", "10", "--retries", "1", "-f",
                    "bv[protocol=https][height<=480][ext=mp4]/b[protocol=https][height<=720]/bv[protocol=https][height<=720]",
                    "https://www.youtube.com/watch?v=" + id }
            };
            using var process = Process.Start(info);
            if (process == null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(request.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                return null;
            }
            await errors;
            if (process.ExitCode != 0 || !Uri.TryCreate((await output).Trim(), UriKind.Absolute, out var stream) ||
                stream.Scheme != "https" || !stream.IdnHost.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
                return null;
            return stream.AbsoluteUri;
        }
        finally { if (_shortcutVideo == request) _shortcutVideo = null; }
    }
    private async Task<object[]> SearchYtDlpResultsAsync(string term, JsonArray? fallbackTerms, CancellationToken token)
    {
        if (!File.Exists(YtDlpPath)) throw new FileNotFoundException("yt-dlp.exe was not found.");
        var queries = new[] { term }.Concat(fallbackTerms?.Select(x => x?.GetValue<string>() ?? "") ?? []).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        var output = new List<object>();
        foreach (var query in queries)
        {
            var psi = new ProcessStartInfo(YtDlpPath, $"ytsearch10:{QuoteProcess(query)} --flat-playlist --dump-single-json --no-warnings --skip-download --socket-timeout 15 --retries 1 --extractor-retries 1") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory };
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Unable to start yt-dlp.");
            var stderrTask = process.StandardError.ReadToEndAsync(token); var json = await process.StandardOutput.ReadToEndAsync(token); await process.WaitForExitAsync(token); var stderr = await stderrTask; if (process.ExitCode != 0) { GameMusicLog($"Search failed query={query} exitCode={process.ExitCode} error={stderr.Trim()}"); continue; }
            using var doc = JsonDocument.Parse(json); if (!doc.RootElement.TryGetProperty("entries", out var entries)) continue;
            foreach (var item in entries.EnumerateArray()) { var id=item.TryGetProperty("id",out var i)?i.GetString():null; var title=item.TryGetProperty("title",out var t)?t.GetString():null; if(string.IsNullOrWhiteSpace(id)||string.IsNullOrWhiteSpace(title))continue; var score=ScoreMusicResult(term,title!,""); if(score<4)continue; output.Add(new { url=$"https://www.youtube.com/watch?v={id}", title, artist="", provider="yt-dlp", mediaId=id, duration="", sourceType="YtDlpReference", score, searchQuery=query }); }
            if (output.Count > 0) break;
        }
        return output.GroupBy(x => ((dynamic)x).mediaId).Select(x=>x.OrderByDescending(v=>(int)((dynamic)v).score).First()).Take(12).ToArray();
    }
    private async Task<ResolvedAudio> ResolveYtDlpAudioAsync(JsonObject args)
    {
        var id=args["mediaId"]?.GetValue<string>()?.Trim()??""; if(id.Length==0||!File.Exists(YtDlpPath)) throw new InvalidDataException("A yt-dlp media ID is required.");
        if (_resolvedAudio.TryGetValue(id, out var cached))
        {
            var token = new Uri(cached.url).AbsolutePath.Trim('/');
            if (cached.expiresAt > DateTimeOffset.UtcNow.AddSeconds(30) && _onlineStreams.ContainsKey(token)) return cached;
            _resolvedAudio.TryRemove(new KeyValuePair<string, ResolvedAudio>(id, cached));
            _onlineStreams.TryRemove(token, out _);
        }
        var retry = args["retry"]?.GetValue<bool>() == true;
        var lazy=_resolveInflight.GetOrAdd(id,key=>new Lazy<Task<ResolvedAudio>>(()=>ResolveYtDlpAudioCoreAsync(key, retry),LazyThreadSafetyMode.ExecutionAndPublication));
        if (lazy.IsValueCreated) GameMusicLog($"Resolver joined in-flight mediaId={id}");
        try { var resolved=await lazy.Value; _resolvedAudio[id]=resolved; return resolved; }
        finally { _resolveInflight.TryRemove(new KeyValuePair<string, Lazy<Task<ResolvedAudio>>>(id, lazy)); }
    }

    private async Task<ResolvedAudio> ResolveYtDlpAudioCoreAsync(string id, bool retry)
    {
        var resolveStarted=Stopwatch.GetTimestamp();
        GameMusicLog($"Resolver invoked provider=yt-dlp mediaId={id}");
        var selector = retry ? "bestaudio[ext=m4a]/bestaudio" : "bestaudio";
        var psi = new ProcessStartInfo(YtDlpPath)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var arg in new[] { "--ignore-config", "--format", selector, "--check-formats", "--dump-single-json",
            "--no-warnings", "--no-playlist", "--socket-timeout", "15", "--retries", "1",
            "https://www.youtube.com/watch?v=" + Uri.EscapeDataString(id) }) psi.ArgumentList.Add(arg);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Unable to start yt-dlp.");
        var errorTask = p.StandardError.ReadToEndAsync();
        var json = await p.StandardOutput.ReadToEndAsync();
        await errorTask;
        await p.WaitForExitAsync();
        if (p.ExitCode != 0)
        {
            GameMusicLog($"No playable audio stream, resolver exit code={p.ExitCode}");
            throw new InvalidOperationException("Unable to load this online theme.");
        }
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;var rawUrl=root.TryGetProperty("url",out var urlNode)?urlNode.GetString():null;if(!Uri.TryCreate(rawUrl,UriKind.Absolute,out var streamUri)){GameMusicLog("Resolver error=invalid stream URL");throw new InvalidOperationException("yt-dlp returned no playable audio stream.");}var format=root.TryGetProperty("format",out var formatNode)?formatNode.GetString()??"unknown":"unknown";var ext=root.TryGetProperty("ext",out var extNode)?extNode.GetString()??"":"";var contentType=ext switch{"m4a"=>"audio/mp4","mp3"=>"audio/mpeg","webm"=>"audio/webm","opus"=>"audio/ogg",_=>"application/octet-stream"};var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);if(root.TryGetProperty("http_headers",out var headerNode))foreach(var property in headerNode.EnumerateObject())if(property.Value.ValueKind==JsonValueKind.String)headers[property.Name]=property.Value.GetString()!;var expiresAt=DateTimeOffset.UtcNow.AddMinutes(10);var expireValue=System.Web.HttpUtility.ParseQueryString(streamUri.Query)["expire"];if(long.TryParse(expireValue,out var unixExpire))expiresAt=DateTimeOffset.FromUnixTimeSeconds(unixExpire).AddMinutes(-1);var token=Guid.NewGuid().ToString("N");_onlineStreams[token]=new OnlineStream(streamUri,headers,contentType,format,expiresAt,id);var elapsed=Stopwatch.GetElapsedTime(resolveStarted).TotalMilliseconds;GameMusicLog($"Stream resolved format={format} mediaType={contentType} headers={string.Join(',',headers.Keys)} resolveMs={elapsed:F0} expiresAt={expiresAt:O}");GameMusicLog("Resolver response created properties=ok,url,mediaId,format,contentType,expiresAt urlPresent=true");return new ResolvedAudio(true,$"https://allyshell.stream/{token}",id,format,contentType,expiresAt);
    }
    private static string QuoteProcess(string value) => $"\"{value.Replace("\"", "\\\"")}\"";
    private void GameMusicLog(string message)
    {
        AppendLog("GameMusic", message);
        Debug.WriteLine($"[GameMusic] {message}");
    }

    internal void LogGamepad(string message)
    {
        try { AppendLog("Gamepad", message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }

    private void AppendLog(string level, string message)
    {
        lock (_logLock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath) ?? throw new InvalidOperationException("Log directory is unavailable."));
            using var stream = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.WriteLine($"{DateTimeOffset.Now:O} [{level}] {message}");
            writer.Flush(); stream.Flush(true);
        }
    }
    private static string? ExtractYouTubeVideoId(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return null;
        if (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)) return uri.AbsolutePath.Trim('/').Split('/')[0];
        if (!uri.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)) return null;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query)["v"];
        if (!string.IsNullOrWhiteSpace(query)) return query;
        var parts = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && parts[0] is "shorts" or "embed" or "live" ? parts[1] : null;
    }

    private sealed record MusicSearchResult(string url,string title,string artist,string provider,string mediaId,string duration,string sourceType,int score,string searchQuery);
    private static async Task<MusicSearchResult[]> SearchMusicResultsAsync(string term, string apiKey, JsonArray? fallbackTerms, CancellationToken token=default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var queries = new List<string> { term };
        if (fallbackTerms is not null) queries.AddRange(fallbackTerms.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0));
        var all = new List<MusicSearchResult>();
        foreach (var query in queries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var endpoint = $"https://www.googleapis.com/youtube/v3/search?part=snippet&type=video&maxResults=25&q={Uri.EscapeDataString(query)}&key={Uri.EscapeDataString(apiKey.Trim())}";
            using var response = await client.GetAsync(endpoint, token); response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
            foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray())
            {
                var id = item.GetProperty("id").GetProperty("videoId").GetString() ?? "";
                var snippet = item.GetProperty("snippet"); var title = snippet.GetProperty("title").GetString() ?? ""; var channel = snippet.GetProperty("channelTitle").GetString() ?? "";
                var score = ScoreMusicResult(term, title, channel); if (score < 4) continue;
                all.Add(new MusicSearchResult($"https://www.youtube.com/watch?v={id}", title, channel, "YouTube", id, "", "YouTubeReference", score, query));
            }
        }
        var selected = all.GroupBy(x => x.mediaId, StringComparer.OrdinalIgnoreCase).Select(x => x.OrderByDescending(r => r.score).First()).OrderByDescending(x => x.score).ThenBy(x => x.title, StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
        if (selected.Length == 0) return selected;
        var durations = await GetVideoDurationsAsync(client, selected.Select(x => x.mediaId), apiKey, token);
        return selected.Select(x => x with { duration = durations.TryGetValue(x.mediaId, out var d) ? d : "" }).ToArray();
    }

    private static async Task<Dictionary<string, string>> GetVideoDurationsAsync(HttpClient client, IEnumerable<string> ids, string apiKey, CancellationToken token)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var joined = string.Join(',', ids);
        using var response = await client.GetAsync($"https://www.googleapis.com/youtube/v3/videos?part=contentDetails&id={Uri.EscapeDataString(joined)}&key={Uri.EscapeDataString(apiKey.Trim())}", token); if (!response.IsSuccessStatusCode) return result;
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
        foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray()) { var id = item.GetProperty("id").GetString() ?? ""; var raw = item.GetProperty("contentDetails").GetProperty("duration").GetString() ?? ""; result[id] = FormatIsoDuration(raw); }
        return result;
    }

    private static string FormatIsoDuration(string raw)
    {
        var match = Regex.Match(raw, "^PT(?:(\\d+)H)?(?:(\\d+)M)?(?:(\\d+)S)?$"); if (!match.Success) return "";
        var h = int.TryParse(match.Groups[1].Value, out var hv) ? hv : 0; var m = int.TryParse(match.Groups[2].Value, out var mv) ? mv : 0; var s = int.TryParse(match.Groups[3].Value, out var sv) ? sv : 0;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }

    private static int ScoreMusicResult(string gameName, string title, string channel)
    {
        var normalizedGame = gameName.Replace(" Main Theme", "", StringComparison.OrdinalIgnoreCase).Trim(); var t = title.ToLowerInvariant(); var c = channel.ToLowerInvariant(); var score = 0;
        if (t.Contains(normalizedGame.ToLowerInvariant())) score += 6; if (t.Contains("main theme")) score += 6; if (t.Contains("main menu")) score += 6; if (t.Contains("title theme")) score += 5;
        if (t.Contains("ost") || t.Contains("original soundtrack") || t.Contains("soundtrack")) score += 4; if (c.Contains("official") || c.Contains("soundtrack")) score += 3;
        if (new[] { "reaction", "gameplay", "walkthrough", "review", "remix", "cover", "extended", "10 hours", "1 hour" }.Any(t.Contains)) score -= 10;
        return score;
    }

    private string? MusicPlaybackUri(LibraryEntry? entry)
    {
        if (entry is null) return null;
        if (entry.MusicSourceType == MusicSourceType.LocalAudioFile && !string.IsNullOrWhiteSpace(entry.LocalAudioPath)) return AssetUri(entry.LocalAudioPath);
        if (entry.MusicSourceType == MusicSourceType.OnlineAudioStream && !string.IsNullOrWhiteSpace(entry.MusicSourceUrl)) return entry.MusicSourceUrl;
        if (entry.MusicSourceType == MusicSourceType.None && !string.IsNullOrWhiteSpace(entry.Artwork.BackgroundMusic.Path)) return AssetUri(entry.Artwork.BackgroundMusic.Path);
        return null;
    }

    private string? LocalMusicFallbackUri(LibraryEntry? entry)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.Artwork.BackgroundMusic.Path)) return null;
        if (entry.MusicSourceType == MusicSourceType.LocalAudioFile) return null;
        return AssetUri(entry.Artwork.BackgroundMusic.Path);
    }

    private static bool MigrateLegacyMusic(List<LibraryEntry> entries)
    {
        var changed = false;
        foreach (var e in entries)
        {
            if (!e.IsManualMusicAssignment && string.Equals(e.ThemeMusicProvider, "iTunes Preview", StringComparison.OrdinalIgnoreCase)) { e.ThemeMusicUrl = null; e.ThemeMusicProvider = null; e.MusicSourceType = MusicSourceType.None; e.MusicSourceUrl = null; e.MusicMediaId = null; e.MusicTrackTitle = null; changed = true; }
            if (e.MusicSourceType == MusicSourceType.None && !string.IsNullOrWhiteSpace(e.Artwork.BackgroundMusic.Path)) { e.MusicSourceType = MusicSourceType.LocalAudioFile; e.LocalAudioPath = e.Artwork.BackgroundMusic.Path; e.MusicProvider = "Local"; changed = true; }
            if (e.MusicSourceType == MusicSourceType.YouTubeReference && string.Equals(e.MusicProvider, "YouTube", StringComparison.OrdinalIgnoreCase)) { e.MusicProvider = "yt-dlp"; e.ThemeMusicProvider = "yt-dlp"; changed = true; }
        }
        return changed;
    }

    private async Task<object> SetGameMusicAsync(JsonObject args)
    {
        var folder=args["folder"]?.GetValue<string>()??""; var url=args["url"]?.GetValue<string>()?.Trim(); if (string.IsNullOrWhiteSpace(url)) throw new InvalidDataException("Music URL is required.");
        if (!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme is not ("http" or "https")) throw new InvalidDataException("Only HTTP/HTTPS music URLs are supported.");
        var isYouTubeReference = url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) || url.Contains("youtu.be", StringComparison.OrdinalIgnoreCase);
        var provider = args["provider"]?.GetValue<string>() ?? "Direct URL";
        if (isYouTubeReference && !string.Equals(provider, "YouTube", StringComparison.OrdinalIgnoreCase) && !string.Equals(provider, "yt-dlp", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("YouTube links require the yt-dlp provider.");
        var entry=await ResolveMusicEntryAsync(folder); var entries=await _library.LoadAsync(); entry=entries.First(x=>x.Id==entry.Id); entry.ThemeMusicUrl=isYouTubeReference?null:url; entry.ThemeMusicProvider=provider; entry.ThemeMusicIsManual=true; entry.MusicSourceType=isYouTubeReference?MusicSourceType.YouTubeReference:MusicSourceType.OnlineAudioStream; entry.MusicProvider=provider; entry.MusicSourceUrl=isYouTubeReference?url:url; entry.MusicMediaId=args["mediaId"]?.GetValue<string>() ?? (isYouTubeReference ? ExtractYouTubeVideoId(url) : null); entry.MusicTrackTitle=args["title"]?.GetValue<string>(); entry.MusicSearchQuery=args["searchQuery"]?.GetValue<string>(); entry.IsManualMusicAssignment=args["manual"]?.GetValue<bool>()!=false; await _library.SaveAsync(entries); Debug.WriteLine($"[GameMusic] Selected music provider={provider} mediaId={entry.MusicMediaId} sourceType={entry.MusicSourceType}"); return new {ok=true};
    }

    private async Task<object> RemoveGameMusicAsync(JsonObject args)
    {
        var entry=await ResolveMusicEntryAsync(args["folder"]?.GetValue<string>()??""); var entries=await _library.LoadAsync(); entry=entries.First(x=>x.Id==entry.Id); entry.ThemeMusicUrl=null; entry.ThemeMusicProvider=null; entry.ThemeMusicIsManual=false; entry.MusicSourceType=MusicSourceType.None; entry.MusicProvider=null; entry.MusicMediaId=null; entry.MusicSourceUrl=null; entry.LocalAudioPath=null; entry.MusicTrackTitle=null; entry.MusicSearchQuery=null; entry.IsManualMusicAssignment=false; entry.Artwork.BackgroundMusic.Path=null; entry.Artwork.BackgroundMusic.Source=ArtworkSource.None; await _library.SaveAsync(entries); return new {ok=true};
    }

    private object StartMusicScrapeJob(JsonObject? args = null)
    {
        lock(_scrapeLock){if(_scrapeCancellation is {IsCancellationRequested:false})throw new InvalidOperationException("A scraping job is already running.");_musicScrapeErrors.Clear();_scrapeCancellation=new CancellationTokenSource();var id=Guid.NewGuid().ToString("N");var mode=args?["mode"]?.GetValue<string>()??"missing";_scrapeStatus=new{id,running=true,done=0,total=0,found=0,assigned=0,skipped=0,noMusicFound=0,playbackUnavailable=0,failed=0,current="",cancelled=false,type="music",mode,errors=Array.Empty<string>()};_=RunMusicScrapeJobAsync(id,mode,_scrapeCancellation.Token);return new{id};}
    }
    private async Task RunMusicScrapeJobAsync(string id,string mode,CancellationToken token)
    {
        var games=(await ScanLibraryAsync()).ToArray(); var entries=await _library.LoadAsync(); var done=0; var found=0; var assigned=0; var skipped=0; var noMusic=0; var unavailable=0; var failed=0;
        foreach(var raw in games)
        {
            if(token.IsCancellationRequested) break;
            var json=JsonSerializer.SerializeToNode(raw,JsonOptions)!.AsObject(); var folder=json["folder"]?.GetValue<string>()??""; var title=json["title"]?.GetValue<string>()??""; var steamAppId=json["steamAppId"]?.GetValue<string>(); var entryId=string.IsNullOrWhiteSpace(steamAppId)?folder:steamAppId; var entry=entries.FirstOrDefault(x=>string.Equals(x.Id,entryId,StringComparison.OrdinalIgnoreCase));
            await PublishMusicScrapeProgressAsync(id,true,done,games.Length,title,found,assigned,skipped,noMusic,unavailable,failed,false); done++;
            if(entry is null && !string.IsNullOrWhiteSpace(entryId)){entry=new LibraryEntry{Id=entryId,Name=title,Target=!string.IsNullOrWhiteSpace(steamAppId)?$"steam://rungameid/{steamAppId}":json["launch"]?.GetValue<string>()??"",WorkingDirectory=Directory.Exists(folder)?folder:null,Kind=!string.IsNullOrWhiteSpace(steamAppId)?ShortcutKind.Uri:ShortcutKind.Exe,SteamAppId=steamAppId,Category="Games"};entries.Add(entry);GameMusicLog($"Scrape created persistent entry gameId={entryId} gameName={title}");}
            if(entry is null){failed++;_musicScrapeErrors.Add($"{title}: library entry not found");continue;}
            if(entry.IsManualMusicAssignment){skipped++;continue;}
            if(mode!="all"&&entry.MusicSourceType!=MusicSourceType.None){skipped++;continue;}
            var query=$"{title} Main Theme";
            try
            {
                var rows=await SearchYtDlpResultsAsync(query,new JsonArray($"{title} Theme Music",$"{title} Main Menu Theme",$"{title} OST"),token); found+=rows.Length;
                if(rows.Length==0){noMusic++;_musicScrapeErrors.Add($"{title}: no music found");continue;}
                var node=JsonSerializer.SerializeToNode(rows[0])!.AsObject(); entry.MusicProvider="yt-dlp"; entry.MusicMediaId=node["mediaId"]?.GetValue<string>(); entry.MusicSourceUrl=node["url"]?.GetValue<string>(); entry.MusicTrackTitle=node["title"]?.GetValue<string>(); entry.MusicSearchQuery=node["searchQuery"]?.GetValue<string>(); entry.MusicSourceType=MusicSourceType.YouTubeReference; entry.IsManualMusicAssignment=false; entry.ThemeMusicUrl=null; entry.ThemeMusicProvider="yt-dlp"; entry.ThemeMusicIsManual=false; await _library.SaveAsync(entries); assigned++;
            }
            catch(Exception ex){failed++;_musicScrapeErrors.Add($"{title}: {ex.Message}");Debug.WriteLine($"[MusicScrape] gameId={folder} gameName={title} query={query} result=failed reason={ex.GetType().Name}:{ex.Message}");}
        }
        await PublishMusicScrapeProgressAsync(id,false,done,games.Length,"",found,assigned,skipped,noMusic,unavailable,failed,token.IsCancellationRequested); lock(_scrapeLock){_scrapeCancellation?.Dispose();_scrapeCancellation=null;}
    }
    private async Task<object> ResetGameMusicAsync(JsonObject args)
    {
        if(_scrapeCancellation is {IsCancellationRequested:false})throw new InvalidOperationException("Cancel the active scraping job before resetting music.");var all=args["scope"]?.GetValue<string>()=="all";var entries=await _library.LoadAsync();foreach(var e in entries){if(all||!e.IsManualMusicAssignment){e.ThemeMusicUrl=null;e.ThemeMusicProvider=null;e.ThemeMusicIsManual=false;e.MusicSourceType=MusicSourceType.None;e.MusicProvider=null;e.MusicMediaId=null;e.MusicSourceUrl=null;e.LocalAudioPath=null;e.MusicTrackTitle=null;e.MusicSearchQuery=null;e.IsManualMusicAssignment=false;}if(all){e.Artwork.BackgroundMusic.Path=null;e.Artwork.BackgroundMusic.Source=ArtworkSource.None;}}await _library.SaveAsync(entries);return new{ok=true};
    }

    private void ShutdownApplication()
    {
        _scrapeCancellation?.Cancel(); _launchCancellation?.Cancel(); _program?.Return(); SetExternalSuspended(true);
        window.Dispatcher.BeginInvoke(async () => { try { await EmitAsync("app-shutdown", new { }); } catch { } try { webView.Dispose(); } catch { } Application.Current.Shutdown(); });
    }

    private async Task<object> ScrapeGameAsync(JsonObject args)
    {
        var folder = args["folder"]?.GetValue<string>() ?? "";
        var game = SteamGameDiscovery.Discover().FirstOrDefault(x =>
            string.Equals(x.InstallDirectory, folder, StringComparison.OrdinalIgnoreCase));
        if (game is null) throw new InvalidOperationException("This entry has no Steam AppID. Search by name is not available yet.");
        if (string.IsNullOrWhiteSpace(DpapiSecretStore.Load(AllyShellPaths.SecretFile)))
            throw new InvalidOperationException("SteamGridDB API key is missing.");
        var match = await _steamGridDb.ResolveSteamAppAsync(game.AppId);
        if (match is null) throw new InvalidOperationException($"No SteamGridDB match was found for Steam AppID {game.AppId}.");
        var grid = (await _steamGridDb.GetArtworkAsync(match.Id, SteamGridDbArtworkType.Grid)).FirstOrDefault();
        var hero = (await _steamGridDb.GetArtworkAsync(match.Id, SteamGridDbArtworkType.Hero)).FirstOrDefault();
        if (grid is null && hero is null) throw new InvalidOperationException("The game was found, but no grid or hero artwork is available.");
        string? icon = null, background = null;
        if (grid is not null) icon = await _steamGridDb.DownloadAsync(grid, game.AppId, SteamGridDbArtworkType.Grid);
        if (hero is not null) background = await _steamGridDb.DownloadAsync(hero, game.AppId, SteamGridDbArtworkType.Hero);
        return new { ok = true, name = match.Name, icon, background, message = $"Artwork downloaded for {match.Name}." };
    }

    private async Task<int> ScrapeSteamLibraryAsync()
    {
        if (string.IsNullOrWhiteSpace(DpapiSecretStore.Load(AllyShellPaths.SecretFile)))
            throw new InvalidOperationException("SteamGridDB API key is missing.");
        var count = 0;
        foreach (var game in SteamGameDiscovery.Discover())
        {
            var match = await _steamGridDb.ResolveSteamAppAsync(game.AppId);
            if (match is null) continue;
            var grid = (await _steamGridDb.GetArtworkAsync(match.Id, SteamGridDbArtworkType.Grid)).FirstOrDefault();
            var hero = (await _steamGridDb.GetArtworkAsync(match.Id, SteamGridDbArtworkType.Hero)).FirstOrDefault();
            if (grid is not null) { await _steamGridDb.DownloadAsync(grid, game.AppId, SteamGridDbArtworkType.Grid); count++; }
            if (hero is not null) await _steamGridDb.DownloadAsync(hero, game.AppId, SteamGridDbArtworkType.Hero);
        }
        return count;
    }

    private object StartScrapeJob()
    {
        lock (_scrapeLock)
        {
            if (_scrapeCancellation is { IsCancellationRequested: false }) throw new InvalidOperationException("A game artwork scraping job is already running.");
            _scrapeCancellation = new CancellationTokenSource();
            var id = Guid.NewGuid().ToString("N");
            _scrapeStatus = new { id, running = true, done = 0, total = 0, completed = 0, failed = 0, current = "", cancelled = false };
            _ = RunScrapeJobAsync(id, _scrapeCancellation.Token);
            return new { id };
        }
    }

    private async Task RunScrapeJobAsync(string id, CancellationToken token)
    {
        var games = SteamGameDiscovery.Discover().ToArray(); var completed = 0; var failed = 0;
        var settings = (await LoadFrontendSettingsAsync()).AsObject(); var scrape = settings["scrape"] as JsonObject;
        var providers = (scrape?["enabledProviders"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>(["steamgridDb"], StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < games.Length && !token.IsCancellationRequested; index++)
        {
            var game = games[index];
            await PublishScrapeProgressAsync(id, true, index, games.Length, completed, failed, game.Name, false);
            try
            {
                var found = false;
                if (providers.Contains("steamgriddb"))
                {
                    var match = await _steamGridDb.ResolveSteamAppAsync(game.AppId, token);
                    if (match is not null)
                    {
                        var grid = (await _steamGridDb.GetArtworkAsync(match.Id, SteamGridDbArtworkType.Grid, token)).FirstOrDefault();
                        var hero = (await _steamGridDb.GetArtworkAsync(match.Id, SteamGridDbArtworkType.Hero, token)).FirstOrDefault();
                        string? gridPath = null, heroPath = null;
                        if (grid is not null && PreferredArtwork(game.AppId, "grid", null) is null) { gridPath = await _steamGridDb.DownloadAsync(grid, game.AppId, SteamGridDbArtworkType.Grid, token); found = true; }
                        if (hero is not null && PreferredArtwork(game.AppId, "hero", null) is null) { heroPath = await _steamGridDb.DownloadAsync(hero, game.AppId, SteamGridDbArtworkType.Hero, token); found = true; }
                        if (gridPath is not null || heroPath is not null)
                        {
                            var library = await _library.LoadAsync(); var entry = library.FirstOrDefault(x => x.Id == game.AppId);
                            if (entry is null) { entry = new LibraryEntry { Id = game.AppId, Name = game.Name, Category = "game", Kind = ShortcutKind.Uri, Target = $"steam://rungameid/{game.AppId}", SteamAppId = game.AppId }; library.Add(entry); }
                            if (gridPath is not null) { entry.Artwork.Cover.Path = gridPath; entry.Artwork.Cover.Source = ArtworkSource.SteamGridDbAutomatic; }
                            if (heroPath is not null) { entry.Artwork.Hero.Path = heroPath; entry.Artwork.Hero.Source = ArtworkSource.SteamGridDbAutomatic; }
                            entry.SuppressAutomaticArtwork = false; await _library.SaveAsync(library);
                        }
                    }
                }
                if (providers.Contains("rawg") && PreferredArtwork(game.AppId, "hero", null) is null) found |= await TryRawgHeroAsync(game.Name, game.AppId, token);
                if (!found && PreferredArtwork(game.AppId, "grid", game.CoverPath) is null) throw new InvalidOperationException("Artwork not found");
                completed++;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex) { failed++; Debug.WriteLine($"Artwork scrape failed appId={game.AppId} type={ex.GetType().Name} message={ex.Message}"); }
            await PublishScrapeProgressAsync(id, true, index + 1, games.Length, completed, failed, game.Name, false);
        }
        await PublishScrapeProgressAsync(id, false, Math.Min(completed + failed, games.Length), games.Length, completed, failed, "", token.IsCancellationRequested);
        lock (_scrapeLock) { _scrapeCancellation?.Dispose(); _scrapeCancellation = null; }
    }

    private static async Task<bool> TryRawgHeroAsync(string name, string entryId, CancellationToken token)
    {
        var key = DpapiSecretStore.Load(AllyShellPaths.RawgSecretFile); if (string.IsNullOrWhiteSpace(key)) return false;
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var response = await client.GetAsync($"https://api.rawg.io/api/games?key={Uri.EscapeDataString(key.Trim())}&search={Uri.EscapeDataString(name)}&page_size=1", token); if (!response.IsSuccessStatusCode) return false;
        await using var stream = await response.Content.ReadAsStreamAsync(token); using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        var result = doc.RootElement.GetProperty("results").EnumerateArray().FirstOrDefault(); if (result.ValueKind == JsonValueKind.Undefined || !result.TryGetProperty("background_image", out var image) || image.ValueKind != JsonValueKind.String) return false;
        var url = image.GetString(); if (string.IsNullOrWhiteSpace(url)) return false; var extension = Path.GetExtension(new Uri(url).AbsolutePath); if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";
        AllyShellPaths.EnsureCreated(); var folder = Path.Combine(AllyShellPaths.RawgArtwork, entryId); Directory.CreateDirectory(folder); var path = Path.Combine(folder, "hero" + extension);
        using var download = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token); if (!download.IsSuccessStatusCode) return false; await using var input = await download.Content.ReadAsStreamAsync(token); await using var output = File.Create(path); await input.CopyToAsync(output, token); return true;
    }

    private async Task PublishScrapeProgressAsync(string id, bool running, int done, int total, int completed, int failed, string current, bool cancelled)
    {
        var status = new { id, running, done, total, completed, failed, remaining = Math.Max(0, total - done), current, cancelled };
        _scrapeStatus = status; await EmitAsync("scrape-progress", status); await EmitAsync("xmb-progress", status);
    }

    private async Task PublishMusicScrapeProgressAsync(string id, bool running, int done, int total, string current, int found, int assigned, int skipped, int noMusicFound, int playbackUnavailable, int failed, bool cancelled)
    {
        var status = new { id, running, done, total, remaining = Math.Max(0, total - done), current, found, assigned, skipped, noMusicFound, playbackUnavailable, failed, cancelled, type = "music", errors = _musicScrapeErrors.ToArray() };
        _scrapeStatus = status; await EmitAsync("scrape-progress", status); await EmitAsync("xmb-progress", status);
    }

    private string? ShortcutIcon(LibraryEntry entry) =>
        ArtworkUri(entry.Artwork.Icon.Path ?? entry.Artwork.Cover.Path ?? entry.Artwork.Logo.Path ?? entry.Artwork.VerticalCover.Path);

    private string? ArtworkUri(string? path) =>
        Uri.TryCreate(path, UriKind.Absolute, out var url) && url.Scheme == "https" ? url.AbsoluteUri : AssetUri(path);

    private string? AssetUri(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))).ToLowerInvariant();
        _assets[token] = Path.GetFullPath(path);
        return $"https://allyshell.asset/{token}";
    }

    private async Task<object> LaunchGameAsync(JsonObject args)
    {
        var target = args["launch"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(target)) return new { ok = false, error = "Missing launch target" };
        var folder = args["folder"]?.GetValue<string>() ?? "";
        var arguments = args["args"] is JsonArray array
            ? string.Join(' ', array.Select(x => QuoteArgument(x?.GetValue<string>() ?? "")))
            : "";
        var entry = (await _library.LoadAsync()).FirstOrDefault(x => string.Equals(x.Id, folder, StringComparison.OrdinalIgnoreCase));
        entry ??= new LibraryEntry
        {
            Id = target.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) ? target[(target.LastIndexOf('/') + 1)..] : target,
            Name = Path.GetFileNameWithoutExtension(target), Target = target, Arguments = arguments,
            WorkingDirectory = Directory.Exists(folder) ? folder : null, Kind = ShortcutKind.Uri
        };
        if (entry.Kind is ShortcutKind.WebUrl or ShortcutKind.ChromeApp)
            return OpenWebApp(new JsonObject { ["url"] = entry.Target });
        if (entry.Target.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) && SteamGameDiscovery.LinkedAppId(entry) != null)
            return StartGame(entry);
        if (entry.UsesShellActivation() || args["program"]?.GetValue<bool>() == true) return StartProgram(entry);
        return StartGame(entry);
    }

    private object StartGame(LibraryEntry entry)
    {
        if (_program != null || window is MainWindow shell && !shell.CanLaunchFromShell)
            return new { ok = false, error = "AllyShell ön planda değil." };
        if (_launchCancellation != null)
        {
            if (GameIdentity(entry) == _activeGameId && window is MainWindow main && main.ResumeTrackedGame())
                return new { ok = true };
            return new { ok = false, error = "Bir oyun zaten çalışıyor." };
        }
        BeginGame(entry);
        return new { ok = true };
    }

    private static string GameIdentity(LibraryEntry entry) =>
        SteamGameDiscovery.LinkedAppId(entry) is { } appId ? "steam:" + appId : entry.Id;

    internal bool TryRecoverGame(int pid)
    {
        if (_program != null || _launchPending || _launchCancellation != null || _lastGame == null ||
            !_session.MatchesPreviousGame(pid)) return false;
        BeginGame(_lastGame, pid);
        return true;
    }

    private void BeginGame(LibraryEntry entry, int? attachPid = null)
    {
        _launchCancellation = new CancellationTokenSource();
        _lastGame = entry;
        _activeGameId = GameIdentity(entry);
        _ = TrackGameAsync(entry, _launchCancellation.Token, attachPid);
    }

    private async Task TrackGameAsync(LibraryEntry entry, CancellationToken token, int? attachPid)
    {
        HomeAvailable = true;
        var ok = false;
        try
        {
            SetExternalSuspended(true);
            await EmitAsync("external-state", new { running = true });
            ok = await _session.LaunchAndTrackAsync(entry, token, hwnd =>
            {
                if (window is MainWindow shell) shell.FocusExistingGame(hwnd);
            }, attachPid);
        }
        catch (Exception ex) { Debug.WriteLine($"Game session failed: {ex.Message}"); }
        finally
        {
            HomeAvailable = false;
            try
            {
                if (!token.IsCancellationRequested && !window.Dispatcher.HasShutdownStarted)
                {
                    if (window is not MainWindow main || main.GameOwnsInput) await RestoreWindowAsync();
                    await EmitAsync("game-exited", new { ok });
                }
            }
            catch (Exception ex) { Debug.WriteLine($"Window restore failed: {ex.Message}"); }
            finally
            {
                SetExternalSuspended(false);
                _launchCancellation?.Dispose();
                _launchCancellation = null;
                _activeGameId = null;
            }
        }
    }

    private void RunSystemAction(string action)
    {
        switch (action)
        {
            case "desktop": case "minimize": window.WindowState = WindowState.Minimized; break;
            case "sleep": Process.Start(new ProcessStartInfo("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0") { UseShellExecute = true }); break;
            case "restart": Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = true }); break;
            case "shutdown": Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { UseShellExecute = true }); break;
            case "exit": ShutdownApplication(); break;
            default: throw new UnauthorizedAccessException("Unsupported system action.");
        }
    }

    private object OpenWebApp(JsonObject args)
    {
        var rawUrl = args["url"]?.GetValue<string>();
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            return new { ok = false, error = "Invalid web address" };
        var browser = FindBrowser();
        if (browser is null) return new { ok = false, error = "Google Chrome or Microsoft Edge was not found" };
        var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AllyShell", "WebApps");
        Directory.CreateDirectory(profile);
        return StartProgram(new LibraryEntry
        {
            Target = browser,
            Arguments = $"--app=\"{url.AbsoluteUri}\" --start-fullscreen --user-data-dir=\"{profile}\""
        }, webApp: true);
    }

    private object StartProgram(LibraryEntry item, bool webApp = false)
    {
        if (_program != null || _launchCancellation != null || window is MainWindow shell && !shell.CanLaunchFromShell)
            return new { ok = false, error = "Another session is active." };
        var program = new ProgramReturn(window, webApp ? item.Target : null);
        try
        {
            // Shell shortcuts and Chromium can hand off to an existing process.
            // Its lifetime is unrelated to the window the user just opened.
            using var process = Process.Start(new ProcessStartInfo(item.Target)
            {
                Arguments = item.Arguments ?? "", WorkingDirectory = item.WorkingDirectory ?? "",
                UseShellExecute = true
            });
            _program = program;
            _ = TrackProgramAsync(program, webApp ? null : item.Id);
            return new { ok = true };
        }
        catch (Exception ex)
        {
            program.Dispose();
            return new { ok = false, error = ex.Message };
        }
    }

    private async Task TrackProgramAsync(ProgramReturn program, string? entryId)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            SetExternalSuspended(true);
            await EmitAsync("external-state", new { running = true, program = true });
            await program.WaitAsync();
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally
        {
            program.Dispose();
            _program = null;
            SetExternalSuspended(false);
            if (!window.Dispatcher.HasShutdownStarted && window is MainWindow { AllowExit: false } shell)
            {
                await EmitAsync("external-state", new { running = false, program = true });
                shell.ShowShell();
                webView.Focus();
                if (entryId != null && program.LeftShell)
                {
                    try { await GameSessionService.RecordProgramAsync(entryId, Stopwatch.GetElapsedTime(started)); }
                    catch (Exception ex) { Debug.WriteLine(ex); }
                }
            }
        }
    }

    private void SetExternalSuspended(bool suspended) => ExternalInputSuspensionChanged?.Invoke(suspended);

    private async Task RestoreWindowAsync()
    {
        await window.Dispatcher.InvokeAsync(() =>
        {
            if (window is MainWindow shell && !shell.CanActivateAfterGame()) return;
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Maximized;
            window.Activate();
            webView.Focus();
        });
        await EmitAsync("external-state", new { running = false });
    }

    private static string? FindBrowser()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        var candidates = roots.SelectMany(root => new[]
        {
            Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe")
        });
        return candidates.FirstOrDefault(File.Exists);
    }

    private static object ShowTouchKeyboard()
    {
        var tabTip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "microsoft shared", "ink", "TabTip.exe");
        var target = File.Exists(tabTip) ? tabTip : "osk.exe";
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); return new { ok = true }; }
        catch (Exception ex) { return new { ok = false, error = ex.Message }; }
    }

    private string? PickFile(JsonObject args)
    {
        var extensions = (args["exts"] as JsonArray)?.Select(x => x?.GetValue<string>()?.TrimStart('.')).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray() ?? [];
        var filter = extensions.Length == 0 ? "All files|*.*" : $"Supported files|{string.Join(';', extensions.Select(x => "*." + x))}|All files|*.*";
        var dialog = new OpenFileDialog { Title = args["title"]?.GetValue<string>() ?? "Choose File", Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog(window) == true ? dialog.FileName : null;
    }

    private string? PickFolder(JsonObject args)
    {
        var dialog = new OpenFolderDialog { Title = args["title"]?.GetValue<string>() ?? "Choose Folder", Multiselect = false };
        return dialog.ShowDialog(window) == true ? dialog.FolderName : null;
    }

    private static string QuoteArgument(string value) => value.Contains(' ') ? $"\"{value.Replace("\"", "\\\"")}\"" : value;

    private async Task WriteLogAsync(JsonObject args)
    {
        var level = args["level"]?.GetValue<string>() ?? "info";
        var message = args["msg"]?.GetValue<string>() ?? "";
        await Task.Run(() => AppendLog(level, message));
    }

    private void Reply(string? id, bool ok, object? result, string? error)
    {
        if (id is null || webView.CoreWebView2 is null) return;
        webView.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "response",
            id,
            ok,
            result,
            error
        }, JsonOptions));
    }
}
