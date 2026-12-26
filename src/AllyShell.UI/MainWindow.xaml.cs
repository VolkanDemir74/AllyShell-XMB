using System.Diagnostics;
using System.IO;
using System.Windows;
using AllyShell.Core.Platform;
using AllyShell.UI.Web;
using Microsoft.Web.WebView2.Core;

namespace AllyShell.UI;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource _padCts = new();
    private WebViewBridge? _webBridge;
    private bool _webFrontendReady;
    private bool _externalInputSuspended;
    // Repeats are valid only for a press delivered during this foreground visit.
    private readonly HashSet<string> _padPresses = [];
    private XInputGamepad? _pad;
    private string _selectedGamepadId = "auto";

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Activated += (_, _) => UpdateWindowAudio(true);
        Deactivated += (_, _) => { _padPresses.Clear(); UpdateWindowAudio(false); };
        StateChanged += (_, _) => UpdateWindowAudio(IsActive);
        IsVisibleChanged += (_, _) => UpdateWindowAudio(IsActive);
    }

    private bool _audioActive;
    private int _audioRevision;

    private void UpdateWindowAudio(bool activated)
    {
        var active = activated && IsVisible && WindowState != WindowState.Minimized;
        if (active == _audioActive) return;
        _audioActive = active;
        var revision = ++_audioRevision;
        if (XmbWebView.CoreWebView2 is { } menu) _ = SetViewAudioAsync(menu, revision);
        if (_youtube?.CoreWebView2 is { } video) _ = SetViewAudioAsync(video, revision);
    }

    private async Task SetViewAudioAsync(CoreWebView2 view, int revision)
    {
        try
        {
            if (!_audioActive) { view.IsMuted = true; return; }
            // Start at zero before releasing the native mute. Another switch can
            // occur while the web process is handling the script.
            await view.ExecuteScriptAsync("window.__allyFadeIn?.()");
            if (revision == _audioRevision && _audioActive)
                view.IsMuted = _youtubeSearching && view == _youtube?.CoreWebView2;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Debug.WriteLine(ex);
        }
    }

    private void StartController()
    {
        _pad = new XInputGamepad { SelectedControllerId = _selectedGamepadId };
        _pad.Diagnostic += message => _webBridge?.LogGamepad(message);
        _pad.ButtonPressed += OnPad;
        _pad.ButtonReleased += OnPadReleased;
        _pad.ButtonRepeated += OnPadRepeat;
        _ = _pad.RunAsync(_padCts.Token);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await InitializeWebFrontendAsync();
    }

    private void OnPad(string button) => Dispatcher.Invoke(() =>
    {
        if (_home != null || _externalInputSuspended || (_webBridge?.HomeAvailable == true && !ShellHasForeground))
        {
            HandleHomePad(button);
            return;
        }
        if (button == "Guide")
        {
            if (GuideHomeEnabled && RecoverForegroundGame()) HandleHomePad(button);
            else ShowShellFromGuide();
            return;
        }
        if (!ShellHasForeground) return;
        _padPresses.Add(button);
        if (RouteYouTubePad(button)) return;
        if (_webFrontendReady && _webBridge is not null)
        {
            var action = MapPadButton(button);
            if (action is not null) _ = _webBridge.EmitAsync("xmb-pad", new { a = action });
            return;
        }
    });

    private void OnPadReleased(string button) => Dispatcher.Invoke(() =>
    {
        if (!_padPresses.Remove(button) || !ShellHasForeground || YouTubeHost.IsVisible) return;
        var action = MapPadButton(button);
        if (!_externalInputSuspended && _webFrontendReady && _webBridge is not null && action is not null)
            _ = _webBridge.EmitAsync("xmb-pad", new { released = action });
    });

    private void OnPadRepeat(string button) => Dispatcher.Invoke(() =>
    {
        if (!_padPresses.Contains(button) || !CanLaunchFromShell || !_webFrontendReady || _webBridge is null) return;
        if (button == "Guide" || RouteYouTubePad(button)) return;
        var action = MapPadButton(button);
        if (action is "left" or "right" or "up" or "down") _ = _webBridge.EmitAsync("xmb-pad", new { a = action, rep = true });
    });

    private static string? MapPadButton(string button) => button switch
    {
        "DPadLeft" => "left", "DPadRight" => "right", "DPadUp" => "up", "DPadDown" => "down",
        "A" => "enter", "B" => "back", "X" => "square", "Y" => "options",
        "LB" => "l1", "RB" => "r1", "LT" => "l2", "RT" => "r2",
        "Back" => "select", "Start" => "start", _ => null
    };

    internal object GetGamepads()
    {
        var devices = _pad?.GetConnectedControllers() ?? new XInputGamepad().GetConnectedControllers();
        if (_selectedGamepadId != "auto" && devices.All(x => x.Id != _selectedGamepadId))
            devices = devices.Append(new GamepadDeviceInfo(_selectedGamepadId, "Previously selected controller (disconnected)", "Unavailable")).ToArray();
        return new { selectedId = _selectedGamepadId, devices };
    }

    internal void SelectGamepad(string? id)
    {
        _selectedGamepadId = string.IsNullOrWhiteSpace(id) ? "auto" : id;
        if (_pad is not null) _pad.SelectedControllerId = _selectedGamepadId;
    }

    private async Task InitializeWebFrontendAsync()
    {
        try
        {
            var frontend = Path.Combine(AppContext.BaseDirectory, "Assets", "Frontend", "MaXMB");
            if (!File.Exists(Path.Combine(frontend, "index.html")))
                throw new DirectoryNotFoundException($"MaXMB frontend was not deployed: {frontend}");

            var profile = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AllyShell", "WebView2");
            Directory.CreateDirectory(profile);
            var environmentOptions = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var environment = await CoreWebView2Environment.CreateAsync(null, profile, environmentOptions);
            await XmbWebView.EnsureCoreWebView2Async(environment);
            XmbWebView.CoreWebView2.IsMuted = !_audioActive;
            // Frontend modules are deployed in-place. Clear only HTTP/module
            // caches so an older JS graph cannot survive a new AllyShell build;
            // localStorage, cookies and user data remain untouched.
            await XmbWebView.CoreWebView2.Profile.ClearBrowsingDataAsync(
                CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage);
#if DEBUG || REMOTE_DEBUG
            await XmbWebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("window.__ALLY_SHELL_DEBUG__=true;");
#endif
            XmbWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "allyshell.local", frontend, CoreWebView2HostResourceAccessKind.DenyCors);
#if DEBUG || REMOTE_DEBUG
            XmbWebView.CoreWebView2.Settings.AreDevToolsEnabled = true;
#else
            XmbWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
#endif
            XmbWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            XmbWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _webBridge = new WebViewBridge(XmbWebView, this);
            try { _webBridge.InitializeReleaseLog(); }
            catch (Exception ex) { MessageBox.Show($"AllyShell log file could not be written:\n{ex.Message}", "AllyShell Logging Error", MessageBoxButton.OK, MessageBoxImage.Error); throw; }
            _webBridge.ExternalInputSuspensionChanged += suspended => Dispatcher.Invoke(() => SetExternalInput(suspended));
            _webBridge.Attach();
            XmbWebView.CoreWebView2.AddWebResourceRequestedFilter(
                "https://allyshell.asset/*", CoreWebView2WebResourceContext.All);
            XmbWebView.CoreWebView2.WebResourceRequested += (_, args) =>
            {
                if (_webBridge.TryResolveAsset(args.Request.Uri, out var assetPath))
                {
                    var stream = new MemoryStream(File.ReadAllBytes(assetPath), writable: false);
                    var type = Path.GetExtension(assetPath).ToLowerInvariant() switch
                    {
                        ".png" => "image/png", ".webp" => "image/webp", ".gif" => "image/gif",
                        ".jpeg" or ".jpg" => "image/jpeg", ".bmp" => "image/bmp",
                        ".webm" => "video/webm", ".mp4" => "video/mp4",
                        ".mp3" => "audio/mpeg", ".m4a" => "audio/mp4", ".wav" => "audio/wav",
                        ".flac" => "audio/flac", ".ogg" => "audio/ogg", ".opus" => "audio/ogg",
                        _ => "application/octet-stream"
                    };
                    args.Response = XmbWebView.CoreWebView2.Environment.CreateWebResourceResponse(
                        stream, 200, "OK", $"Content-Type: {type}\r\nCache-Control: private, max-age=300\r\nAccess-Control-Allow-Origin: https://allyshell.local");
                }
                else
                {
                    args.Response = XmbWebView.CoreWebView2.Environment.CreateWebResourceResponse(
                        null, 404, "Not Found", "Content-Type: text/plain");
                }
            };
            XmbWebView.CoreWebView2.AddWebResourceRequestedFilter(
                "https://allyshell.stream/*", CoreWebView2WebResourceContext.Media);
            XmbWebView.CoreWebView2.WebResourceRequested += async (_, args) =>
            {
                if (!args.Request.Uri.StartsWith("https://allyshell.stream/", StringComparison.OrdinalIgnoreCase)) return;
                var deferral = args.GetDeferral();
                try
                {
                    var range = args.Request.Headers.GetHeader("Range");
                    var result = await _webBridge.FetchOnlineStreamAsync(args.Request.Uri, range);
                    var headers = $"Content-Type: {result.ContentType}\r\nCache-Control: no-store\r\nAccept-Ranges: bytes";
                    if (!string.IsNullOrWhiteSpace(result.ContentRange)) headers += $"\r\nContent-Range: {result.ContentRange}";
                    var stream = result.Data is null ? null : new MemoryStream(result.Data, writable: false);
                    args.Response = XmbWebView.CoreWebView2.Environment.CreateWebResourceResponse(stream, result.Status, result.Status is >= 200 and < 300 ? "OK" : "Upstream Error", headers);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Online music proxy failed: {ex.Message}");
                    args.Response = XmbWebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 502, "Bad Gateway", "Content-Type: text/plain");
                }
                finally { deferral.Complete(); }
            };
            XmbWebView.NavigationStarting += (_, _) => _webFrontendReady = false;
            XmbWebView.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess)
                {
                    Debug.WriteLine($"XMB yüklenemedi: {args.WebErrorStatus}");
                    ShowStartupError();
                    return;
                }
                _webFrontendReady = true;
                if (_inTray) SuspendFrontend();
                XmbWebView.Focus();
                _ = _webBridge.EmitAsync("xmb-pad", new { native = true });
            };
            XmbWebView.Source = new Uri("https://allyshell.local/index.html?v=home-sort-fix-v6");
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            try
            {
                var logs = Path.Combine(AllyShell.Core.Data.AllyShellPaths.Root, "Logs");
                Directory.CreateDirectory(logs);
                File.AppendAllText(Path.Combine(logs, "webview.log"),
                    $"{DateTimeOffset.Now:O} [startup] XMB initialization failed: {ex}{Environment.NewLine}");
            }
            catch (Exception logError) { Debug.WriteLine(logError); }
            ShowStartupError();
        }
    }

    private void ShowStartupError()
    {
        _webFrontendReady = false;
        WebFrontendHost.Visibility = Visibility.Collapsed;
        StartupError.Visibility = Visibility.Visible;
    }

    private void ExitAfterStartupError(object sender, RoutedEventArgs e)
    {
        AllowExit = true;
        Application.Current.Shutdown();
    }

    protected override void OnClosed(EventArgs e)
    {
        DisposeTray();
        SetExternalInput(false);
        CloseYouTube(notify: false);
        _padCts.Cancel();
        base.OnClosed(e);
    }
}
