using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AllyShell.Core.Audio;
using AllyShell.Core.Library;
using AllyShell.Core.Launching;
using AllyShell.Core.Integrations;
using AllyShell.Core.Platform;
using AllyShell.Core.Theming;
using AllyShell.UI.Backgrounds;
using AllyShell.UI.Web;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace AllyShell.UI;

public partial class MainWindow : Window
{
    private readonly XmbViewSettings _view = new();
    private readonly List<XmbDisplayCategory> _categories;
    private readonly int[] _selectedItems;
    private readonly CancellationTokenSource _padCts = new();
    private CancellationTokenSource? _backgroundCts;
    private SoundSettings _settings = SoundSettings.CreateDefault();
    private MenuSoundService? _sound;
    private int _category = 2;
    private bool _optionsOpen;
    private bool _launching;
    private CancellationTokenSource? _launchCts;
    private readonly LibraryRepository _libraryRepository = new();
    private readonly GameSessionService _session = new();
    private readonly SteamGridDbService _steamGridDb = new();
    private readonly List<ContextAction> _contextActions = [];
    private AllyTheme _committedTheme = ThemeService.BuiltIns[0];
    private BackgroundSettings _backgroundSettings = new();
    private readonly Stack<(List<XmbDisplayItem> Items,int Index)> _settingsHistory = new();
    private bool _selectorOpen;
    private Action<SelectorOption>? _selectorPreview;
    private Action<SelectorOption>? _selectorCommit;
    private Action? _selectorCancel;
    private Image _visibleBackground;
    private Image _incomingBackground;
    private WebViewBridge? _webBridge;
    private bool _webFrontendReady;
    private bool _webFrontendInitialized;
    private bool _legacyInputEnabled;
    private bool _externalInputSuspended;
    // Repeats are valid only for a press delivered during this foreground visit.
    private readonly HashSet<string> _padPresses = [];
    private XInputGamepad? _pad;
    private string _selectedGamepadId = "auto";

    public MainWindow()
    {
        InitializeComponent();
        _visibleBackground = BackgroundOld;
        _incomingBackground = BackgroundNew;
        _categories = CreateCategories();
        _selectedItems = new int[_categories.Count];
        CategoryStrip.ItemsSource = _categories;
        Loaded += OnLoaded;
        Deactivated += (_, _) => _padPresses.Clear();
        SizeChanged += (_, _) => PositionAxes(false);
    }

    private static List<XmbDisplayCategory> CreateCategories()
    {
        var games = SteamGameDiscovery.Discover()
            .Select(g => new XmbDisplayItem { Id="steam-"+g.AppId, Title = g.Name, Subtitle = "Steam", Status = "Oynamaya hazır", Glyph = "\uE7FC", ImagePath = g.CoverPath, BackgroundPath = g.BackgroundPath, Action = $"steam://rungameid/{g.AppId}", InstallDirectory=g.InstallDirectory, IsGame=true })
            .ToList();
        if (games.Count == 0) games.Add(new() { Title = "Steam oyunları bulunamadı", Subtitle = "Steam", Status = "Kütüphaneyi yeniden tara", Glyph = "\uE7FC" });
        var settings = new List<XmbDisplayItem> { new(){Title="Ses yönetimi",Subtitle="Ayarlar",Glyph="\uE767",ImagePath=SystemIcon("menu_audio.png"),SettingKey="sound-menu"}, new(){Title="Görünüm",Subtitle="Ayarlar",Glyph="\uE790",ImagePath=SystemIcon("menu_ui.png"),SettingKey="appearance"}, new(){Title="SteamGridDB",Subtitle="Entegrasyonlar",Glyph="\uE774",ImagePath=SystemIcon("menu_network.png")}, new(){Title="Kütüphane Yönetimi",Subtitle="Ayarlar",Glyph="\uE710",ImagePath=SystemIcon("database.png"),SettingKey="library"} };
        return
        [
            new() { Title="Ayarlar", Glyph="\uE713", IconPath=SystemIcon("settings.png"), Items=settings },
            new() { Title="Medya", Glyph="\uE8B2", IconPath=SystemIcon("movies.png"), Items=[new(){Title="YouTube",Subtitle="Medya",Glyph="\uE714"},new(){Title="Netflix",Subtitle="Medya",Glyph="\uE8B2"},new(){Title="Spotify",Subtitle="Medya",Glyph="\uE189"},new(){Title="Yerel medya",Subtitle="Medya",Glyph="\uE8B2",ImagePath=SystemIcon("folder.png")}] },
            new() { Title="Oyunlar", Glyph="\uE7FC", IconPath=SystemIcon("core.png"), Items=games },
            new() { Title="Uygulamalar", Glyph="\uE71D", IconPath=SystemIcon("menu_playlist.png"), Items=[new(){Title="AnyDesk",Subtitle="Uygulama",Glyph="\uE8AF",IsApplication=true},new(){Title="Chrome",Subtitle="Uygulama",Glyph="\uE774",IsApplication=true},new(){Title="Lantern",Subtitle="Uygulama",Glyph="\uE774",IsApplication=true},new(){Title="Steam",Subtitle="Uygulama",Glyph="\uE7FC",IsApplication=true,Action="steam://open/main"}] },
            new() { Title="Güç ve Sistem", Glyph="\uE7E8", IconPath=SystemIcon("menu_power.png"), Items=[new(){Title="Masaüstüne dön",Subtitle="Sistem",Glyph="\uE8FC",ImagePath=SystemIcon("resume.png")},new(){Title="Yeniden başlat",Subtitle="Sistem",Glyph="\uE777",ImagePath=SystemIcon("reload.png")},new(){Title="Uyku",Subtitle="Sistem",Glyph="\uE708",ImagePath=SystemIcon("menu_pause.png")},new(){Title="AllyShell'den çık",Subtitle="Sistem",Glyph="\uE8BB",ImagePath=SystemIcon("menu_exit.png")}] }
        ];
    }

    private static string SystemIcon(string name) => Path.Combine(AppContext.BaseDirectory,"Assets","Icons","System","XMB",name);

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
        var settingsPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AllyShell","settings.json");
        _settings=await SoundSettings.LoadAsync(settingsPath);
        if(_settings.ActivePackage=="Default"){var manifest=await SoundSettings.LoadPackageManifestAsync(Path.Combine(AppContext.BaseDirectory,"Assets","Sounds","XMB","soundpack.json"));if(manifest is not null){manifest.Enabled=_settings.Enabled;manifest.Volume=_settings.Volume;_settings=manifest;try{await _settings.SaveAsync(settingsPath);}catch(Exception ex){System.Diagnostics.Debug.WriteLine($"Sound settings could not be persisted during startup: {ex.Message}");}}}
        _committedTheme=await ThemeService.LoadAsync(); ApplyTheme(_committedTheme);
        _backgroundSettings=await BackgroundSettingsStore.LoadAsync();_backgroundSettings.ThemeColor=_committedTheme.Background;RefreshBackgroundSurface();
        await MergePersistedLibraryAsync();
        // The WebView frontend owns menu/startup audio. Keeping the legacy WPF
        // player active would play a second sound for the same input.
        _sound = _webFrontendInitialized ? null : new MenuSoundService(_settings, Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", _settings.ActivePackage));
        UpdateSelection(false);
        PositionAxes(false);
        // Startup audio belongs exclusively to MaXMB's intro. The legacy WPF
        // fallback must never emit a second/early Startup event.
        _sound?.StartMusic();
        ShowMainHints();
        _session.StateChanged += state => Dispatcher.Invoke(() => OnSessionStateChanged(state));
        if (_legacyInputEnabled) Focus();
        else if (_webFrontendReady) XmbWebView.Focus();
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
        // A pending WebView navigation must never activate the hidden WPF selection.
        if (!_legacyInputEnabled) return;
        if (_launching) { if(button=="B") CancelLaunch(); return; }
        if (_selectorOpen) { HandleSelectorInput(button); return; }
        if (_optionsOpen) { HandleContextInput(button); return; }
        switch (button)
        {
            case "DPadLeft": case "LB": MoveCategory(-1); break;
            case "DPadRight": case "RB": MoveCategory(1); break;
            case "DPadUp": MoveItem(-1); break;
            case "DPadDown": MoveItem(1); break;
            case "A": ActivateSelection(); break;
            case "B": Back(); break;
            case "Back": ToggleOptions(); break;
            case "Y": ToggleOptions(); break;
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
            _webFrontendInitialized = true;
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
                        stream, 200, "OK", $"Content-Type: {type}\r\nCache-Control: private, max-age=300");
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
            WebFrontendHost.Visibility = Visibility.Collapsed;
            FallbackStatus.Visibility = Visibility.Visible;
            _webFrontendReady = false;
            _legacyInputEnabled = true;
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!_legacyInputEnabled || _externalInputSuspended) return;
        if (_launching) { if(e.Key==Key.Escape) CancelLaunch(); return; }
        if (_selectorOpen) { HandleSelectorInput(e.Key switch{Key.Up=>"DPadUp",Key.Down=>"DPadDown",Key.Enter=>"A",Key.Escape=>"B",_=>""});return; }
        if (_optionsOpen) { HandleContextInput(e.Key switch { Key.Up=>"DPadUp",Key.Down=>"DPadDown",Key.Enter=>"A",Key.Escape=>"B",Key.Back=>"Back",_=>"" }); return; }
        if (e.Key == Key.Left) MoveCategory(-1);
        else if (e.Key == Key.Right) MoveCategory(1);
        else if (e.Key == Key.Up) MoveItem(-1);
        else if (e.Key == Key.Down) MoveItem(1);
        else if (e.Key == Key.Enter) ActivateSelection();
        else if (e.Key == Key.Escape) Back();
        else if (e.Key == Key.Y) ToggleOptions();
    }

    private void MoveCategory(int delta)
    {
        var next = Math.Clamp(_category + delta, 0, _categories.Count - 1);
        if (next == _category) return;
        _category = next;
        _sound?.Play(AudioEvent.HorizontalMove);
        UpdateSelection(true);
    }

    private void MoveItem(int delta)
    {
        var count = _categories[_category].Items.Count;
        var next = Math.Clamp(_selectedItems[_category] + delta, 0, count - 1);
        if (next == _selectedItems[_category]) return;
        _selectedItems[_category] = next;
        _sound?.Play(delta<0?AudioEvent.VerticalUp:AudioEvent.VerticalDown);
        UpdateSelection(true);
    }

    private void UpdateSelection(bool animate)
    {
        for (var i = 0; i < _categories.Count; i++) _categories[i].IsSelected = i == _category;
        var items = _categories[_category].Items;
        for (var i = 0; i < items.Count; i++) items[i].IsSelected = i == _selectedItems[_category];
        ContentColumn.ItemsSource = items;
        PositionAxes(animate);
        Dispatcher.BeginInvoke(() => AnimateContainers(CategoryStrip, _category), DispatcherPriority.Loaded);
        Dispatcher.BeginInvoke(() => AnimateContainers(ContentColumn, _selectedItems[_category]), DispatcherPriority.Loaded);
        ScheduleBackground(items[_selectedItems[_category]]);
        if(items[_selectedItems[_category]].Theme is { } preview) ApplyTheme(preview);
    }

    private void PositionAxes(bool animate)
    {
        if (Root.ActualWidth <= 0 || Root.ActualHeight <= 0) return;
        var focusX = Root.ActualWidth * _view.ContentAxisXRatio;
        var categoryTop=Root.ActualHeight*_view.CategoryAxisYRatio-59;
        Canvas.SetTop(CategoryStrip, categoryTop);
        var contentTop=categoryTop+118;
        ContentViewport.Margin=new Thickness(0,contentTop,0,82);
        Canvas.SetLeft(ContentColumn, focusX - 110);
        AnimateTo(CategoryStripTransform, TranslateTransform.XProperty, focusX - 80 - _category * _view.CategorySpacing, animate ? _view.HorizontalDurationMs : 0);
        AnimateTo(ContentColumnTransform, TranslateTransform.YProperty, Root.ActualHeight * _view.ContentFocusYRatio-contentTop-63-_selectedItems[_category]*_view.ContentSpacing, animate ? _view.VerticalDurationMs : 0);
        if (animate) ContentColumn.BeginAnimation(OpacityProperty, new DoubleAnimation(.35, 1, TimeSpan.FromMilliseconds(_view.VerticalDurationMs)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } }, HandoffBehavior.SnapshotAndReplace);
    }

    private static void AnimateTo(Animatable target, DependencyProperty property, double value, int duration)
    {
        if (duration == 0) { target.BeginAnimation(property, null); target.SetValue(property, value); return; }
        target.BeginAnimation(property, new DoubleAnimation(value, TimeSpan.FromMilliseconds(duration)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } }, HandoffBehavior.SnapshotAndReplace);
    }

    private static void AnimateContainers(ItemsControl control, int selected)
    {
        for (var i = 0; i < control.Items.Count; i++)
        {
            if (control.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter presenter) continue;
            FrameworkElement target=presenter;
            if(control.Name=="ContentColumn"){presenter.RenderTransform=Transform.Identity;target=FindNamedElement(presenter,"ArtworkHost")??presenter;}
            target.RenderTransformOrigin = new Point(.5, .5);
            if (target.RenderTransform is not ScaleTransform scale) target.RenderTransform = scale = new ScaleTransform(1, 1);
            var targetScale = i == selected ? 1d : control.Name == "CategoryStrip" ? .72d : .62d;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } }, HandoffBehavior.SnapshotAndReplace);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } }, HandoffBehavior.SnapshotAndReplace);
        }
    }
    private static FrameworkElement? FindNamedElement(DependencyObject root,string name){if(root is FrameworkElement element&&element.Name==name)return element;for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var found=FindNamedElement(VisualTreeHelper.GetChild(root,i),name);if(found is not null)return found;}return null;}

    private async void ScheduleBackground(XmbDisplayItem item)
    {
        _backgroundCts?.Cancel();
        _backgroundCts = new CancellationTokenSource();
        var token = _backgroundCts.Token;
        if (!_backgroundSettings.ShowDynamicGameBackgrounds || _category != 2 || string.IsNullOrWhiteSpace(item.BackgroundPath) || !File.Exists(item.BackgroundPath)) { FadeBackground(null); return; }
        try { await Task.Delay(_view.BackgroundDelayMs, token); if (!token.IsCancellationRequested) FadeBackground(item.BackgroundPath); } catch (OperationCanceledException) { }
    }

    private void FadeBackground(string? path)
    {
        if (path is null) { AnimatedBackground.Visibility=Visibility.Visible;_visibleBackground.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(_view.BackgroundFadeMs))); _incomingBackground.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(_view.BackgroundFadeMs))); return; }
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.UriSource = new Uri(path); image.EndInit(); image.Freeze();
        _incomingBackground.Source = image;
        _incomingBackground.Opacity = 0;
        _visibleBackground.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(_view.BackgroundFadeMs)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } }, HandoffBehavior.SnapshotAndReplace);
        var fadeIn = new DoubleAnimation(0, .68, TimeSpan.FromMilliseconds(_view.BackgroundFadeMs)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        fadeIn.Completed += (_, _) => {(_visibleBackground, _incomingBackground) = (_incomingBackground, _visibleBackground);AnimatedBackground.Visibility=Visibility.Collapsed;};
        _incomingBackground.BeginAnimation(OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
    }

    private async void ActivateSelection()
    {
        var item = _categories[_category].Items[_selectedItems[_category]];
        if(item.SettingKey=="appearance"){_sound?.Play(AudioEvent.Confirm);EnterSettingsMenu([new(){Title="Tema",Subtitle="Görünüm",Glyph="\uE790",SettingKey="theme-menu"},new(){Title="Arka Plan",Subtitle="Görünüm",Glyph="\uE91B",SettingKey="background-menu"}]);return;}
        if(item.SettingKey=="sound-menu"){_sound?.Play(AudioEvent.Confirm);EnterSettingsMenu([new(){Title="Ses paketi",Subtitle="Ses",ImagePath=SystemIcon("menu_audio.png"),Glyph="\uE767",SettingKey="sound-package"},new(){Title="Menü müziği",Subtitle="Ses",ImagePath=SystemIcon("music.png"),Glyph="\uE189",SettingKey="sound-music"},new(){Title="Müzik seviyesi",Subtitle="Ses",ImagePath=SystemIcon("menu_volume_med.png"),Glyph="\uE767",SettingKey="sound-music-volume"}]);return;}
        if(item.SettingKey is { } soundKey&&soundKey.StartsWith("sound-")){_sound?.Play(AudioEvent.Confirm);OpenSoundSelector(soundKey);return;}
        if(item.SettingKey=="theme-menu"){_sound?.Play(AudioEvent.Confirm);EnterSettingsMenu([new(){Title="Renk",Subtitle="Tema",Status=_committedTheme.Name,Glyph="\uE790",SettingKey="theme-color"}]);return;}
        if(item.SettingKey=="theme-color"){_sound?.Play(AudioEvent.Confirm);OpenThemeSelector();return;}
        if(item.SettingKey=="background-menu"){_sound?.Play(AudioEvent.Confirm);EnterSettingsMenu(CreateBackgroundMenu());return;}
        if(item.SettingKey=="bg-custom-image"){_sound?.Play(AudioEvent.Confirm);await SelectCustomBackgroundAsync();return;}
        if(item.SettingKey=="bg-reset"){_sound?.Play(AudioEvent.Confirm);_backgroundSettings=new BackgroundSettings{ThemeColor=_committedTheme.Background,WaveColor=_committedTheme.ActiveIcon};RefreshBackgroundSurface();await BackgroundSettingsStore.SaveAsync(_backgroundSettings);return;}
        if(item.SettingKey is { } key&&key.StartsWith("bg-")){_sound?.Play(AudioEvent.Confirm);OpenBackgroundSelector(key);return;}
        if(item.SettingKey=="library"){_sound?.Play(AudioEvent.Confirm);EnterSettingsMenu([new(){Title="Oyun ekle",Subtitle="Kütüphane Yönetimi",Glyph="\uE710",SettingKey="add-game"},new(){Title="Uygulama ekle",Subtitle="Kütüphane Yönetimi",Glyph="\uE710",SettingKey="add-app"}]);return;}
        if(_category==0&&item.Title=="SteamGridDB"){_sound?.Play(AudioEvent.Confirm);new SteamGridDbSettingsWindow{Owner=this}.ShowDialog();return;}
        if(item.SettingKey is "add-app" or "add-game"){_sound?.Play(AudioEvent.Confirm);await AddApplicationAsync(item.SettingKey=="add-game");return;}
        if (string.IsNullOrWhiteSpace(item.Action)) return;
        if (!item.IsGame) { _sound?.Play(AudioEvent.Confirm); try { Process.Start(new ProcessStartInfo(item.Action) { UseShellExecute = true }); } catch { _sound?.Play(AudioEvent.Error); } return; }
        if (_launching) return;
        _launching=true; _launchCts=new(); _sound?.Play(AudioEvent.GameLaunch); LaunchTitle.Text=item.Title; LaunchArtwork.Source=LoadBitmap(item.ImagePath); LaunchOverlay.Visibility=Visibility.Visible; HintBar.SetHints(("B","Geri dön"));
        var entry=new LibraryEntry{Id=item.Id,Name=item.Title,Category="Games",Kind=ShortcutKind.Uri,Target=item.Action,WorkingDirectory=item.InstallDirectory,SteamAppId=item.Id.Replace("steam-","")};
        var success=await _session.LaunchAndTrackAsync(entry,_launchCts.Token);
        if(!success&&_session.State==GameSessionState.Failed){LaunchOverlay.Visibility=Visibility.Collapsed;_launching=false;Show();Activate();ShowMainHints();_sound?.Play(AudioEvent.Error);MessageBox.Show(this,"Oyun işlemi algılanamadı. Başlatma ayarlarından process eşleştirmesi yapabilirsiniz.","Başlatma başarısız",MessageBoxButton.OK,MessageBoxImage.Warning);}
    }

    private void Back()
    {
        if (_optionsOpen) { _optionsOpen = false; OptionsPanel.Visibility = Visibility.Collapsed; ShowMainHints(); _sound?.Play(AudioEvent.Back); return; }
        if(_category==0&&_settingsHistory.Count>0){var previous=_settingsHistory.Pop();var items=_categories[0].Items;items.Clear();items.AddRange(previous.Items);_selectedItems[0]=previous.Index;UpdateSelection(true);_sound?.Play(AudioEvent.Back);return;}
        ApplyTheme(_committedTheme);_sound?.Play(AudioEvent.Back);
    }

    private void ToggleOptions()
    {
        _optionsOpen = !_optionsOpen;
        OptionsPanel.Visibility = _optionsOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_optionsOpen) { BuildContextMenu(); HintBar.SetHints(("DPad", "Seç"), ("A", "Onayla"), ("B", "Kapat"), ("Select", "Kapat")); } else ShowMainHints();
        _sound?.Play(_optionsOpen ? AudioEvent.ContextOpen : AudioEvent.ContextClose);
    }

    private void ShowMainHints() => HintBar.SetHints(("DPad", "Gezin"), ("A", "Aç"), ("B", "Geri"), ("Select", "Seçenekler"), ("LB+RB", "Kategori"));

    private void BuildContextMenu()
    {
        _contextActions.Clear();var item=_categories[_category].Items[_selectedItems[_category]];
        _contextActions.Add(new(item.IsGame?"Başlat":"Aç",()=>{CloseOptions();ActivateSelection();}));
        _contextActions.Add(new("Kapak görselini dosyadan seç",()=>SelectArtwork(item,"cover")));
        _contextActions.Add(new("Arka planı dosyadan seç",()=>SelectArtwork(item,"hero")));
        if(item.IsGame)_contextActions.Add(new("SteamGridDB'den kapak seç",()=>SelectSteamGridDbArtwork(item)));
        if(item.IsGame){_contextActions.Add(new("Favoriye ekle / çıkar",()=>ToggleFavorite(item)));_contextActions.Add(new("Başlatma ayarları",()=>ShowProcessMappingInfo()));if(!string.IsNullOrWhiteSpace(item.InstallDirectory))_contextActions.Add(new("Kurulum klasörünü aç",()=>Process.Start(new ProcessStartInfo(item.InstallDirectory){UseShellExecute=true})));_contextActions.Add(new("Kütüphanede gizle",()=>HideItem(item)));}
        else if(item.IsApplication)_contextActions.Add(new("Kısayolu kaldır",()=>HideItem(item)));
        ContextList.ItemsSource=_contextActions.Select(x=>x.Title);ContextList.SelectedIndex=0;
    }

    private void HandleContextInput(string button)
    {
        if(button is "B" or "Back"){CloseOptions();return;}if(button=="DPadUp"&&ContextList.SelectedIndex>0){ContextList.SelectedIndex--;_sound?.Play(AudioEvent.VerticalMove);}else if(button=="DPadDown"&&ContextList.SelectedIndex<_contextActions.Count-1){ContextList.SelectedIndex++;_sound?.Play(AudioEvent.VerticalMove);}else if(button=="A"&&ContextList.SelectedIndex>=0){_sound?.Play(AudioEvent.Confirm);_contextActions[ContextList.SelectedIndex].Execute();}
    }
    private void CloseOptions(){_optionsOpen=false;OptionsPanel.Visibility=Visibility.Collapsed;ShowMainHints();}
    private async void SelectArtwork(XmbDisplayItem item,string slot){var dialog=new OpenFileDialog{Filter="Görseller|*.png;*.jpg;*.jpeg;*.webp;*.bmp"};if(dialog.ShowDialog(this)!=true)return;var path=await _libraryRepository.ImportArtworkAsync(item.Id,dialog.FileName,slot);if(slot=="cover")item.ImagePath=path;else{item.BackgroundPath=path;ScheduleBackground(item);}var entries=await _libraryRepository.LoadAsync();var entry=entries.FirstOrDefault(x=>x.Id==item.Id);if(entry is null){entry=new(){Id=item.Id,Name=item.Title,Category=item.IsGame?"Games":"Applications",Target=item.Action??""};entries.Add(entry);}var artworkSlot=slot=="cover"?entry.Artwork.Cover:entry.Artwork.Hero;artworkSlot.Path=path;artworkSlot.Source=ArtworkSource.Manual;await _libraryRepository.SaveAsync(entries);CloseOptions();}
    private async void ToggleFavorite(XmbDisplayItem item){var entries=await _libraryRepository.LoadAsync();var entry=entries.FirstOrDefault(x=>x.Id==item.Id);if(entry is null){entry=new(){Id=item.Id,Name=item.Title,Target=item.Action??"",Category=item.IsGame?"Games":"Applications"};entries.Add(entry);}entry.IsFavorite=!entry.IsFavorite;await _libraryRepository.SaveAsync(entries);CloseOptions();}
    private async void SelectSteamGridDbArtwork(XmbDisplayItem item){CloseOptions();var appId=item.Id.StartsWith("steam-")?item.Id[6..]:null;var game=!string.IsNullOrWhiteSpace(appId)?await _steamGridDb.ResolveSteamAppAsync(appId):null;if(game is null){var matches=await _steamGridDb.SearchAsync(item.Title);if(matches.Count!=1){MessageBox.Show(this,matches.Count==0?"Eşleşme bulunamadı veya API anahtarı ayarlı değil.":"Birden fazla oyun eşleşti; rastgele seçim yapılmadı.","SteamGridDB");return;}game=matches[0];}var artwork=await _steamGridDb.GetArtworkAsync(game.Id,SteamGridDbArtworkType.Grid);var browser=new SteamGridDbBrowserWindow(artwork){Owner=this};if(browser.ShowDialog()!=true||browser.SelectedArtwork is null)return;var path=await _steamGridDb.DownloadAsync(browser.SelectedArtwork,item.Id,SteamGridDbArtworkType.Grid);item.ImagePath=path;var entries=await _libraryRepository.LoadAsync();var entry=entries.FirstOrDefault(x=>x.Id==item.Id);if(entry is null){entry=new(){Id=item.Id,Name=item.Title,Category="Games",Target=item.Action??""};entries.Add(entry);}entry.SteamGridDbGameId=game.Id;entry.Artwork.Cover.Path=path;entry.Artwork.Cover.Source=ArtworkSource.SteamGridDbSelected;await _libraryRepository.SaveAsync(entries);}
    private void HideItem(XmbDisplayItem item){_categories[_category].Items.Remove(item);_selectedItems[_category]=Math.Clamp(_selectedItems[_category],0,Math.Max(0,_categories[_category].Items.Count-1));CloseOptions();UpdateSelection(false);}
    private void ShowProcessMappingInfo(){MessageBox.Show(this,"Bu oyun için gerçek EXE adı library.json içindeki ProcessName alanına yazılabilir.","Process eşleştirmesi");}
    private void CancelLaunch(){_launchCts?.Cancel();LaunchOverlay.Visibility=Visibility.Collapsed;_launching=false;Show();ShowMainHints();}
    private void OnSessionStateChanged(GameSessionState state){if(state==GameSessionState.Running){_sound?.StopMusic();LaunchOverlay.Visibility=Visibility.Collapsed;Hide();}else if(state is GameSessionState.Returning or GameSessionState.Failed){Show();Activate();}else if(state==GameSessionState.Idle){_launching=false;LaunchOverlay.Visibility=Visibility.Collapsed;_sound?.StartMusic();ShowMainHints();}}
    private static BitmapImage? LoadBitmap(string? path){if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return null;var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.UriSource=new Uri(path);b.EndInit();b.Freeze();return b;}
    private void ApplyTheme(AllyTheme theme){try{Background=(Brush)new BrushConverter().ConvertFromString(theme.Background)!;}catch{Background=Brushes.Black;}if(_backgroundSettings.UseThemeColor){_backgroundSettings.ThemeColor=theme.Background;_backgroundSettings.WaveColor=theme.ActiveIcon;RefreshBackgroundSurface();}}
    private async Task AddApplicationAsync(bool game){var dialog=new OpenFileDialog{Filter="Uygulamalar ve kısayollar|*.exe;*.lnk|Tüm dosyalar|*.*"};if(dialog.ShowDialog(this)!=true)return;var entries=await _libraryRepository.LoadAsync();if(entries.Any(x=>string.Equals(Path.GetFullPath(x.Target),Path.GetFullPath(dialog.FileName),StringComparison.OrdinalIgnoreCase))){MessageBox.Show(this,"Bu hedef zaten eklenmiş.","AllyShell");return;}var entry=new LibraryEntry{Name=Path.GetFileNameWithoutExtension(dialog.FileName),Category=game?"Games":"Applications",Kind=dialog.FileName.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)?ShortcutKind.Lnk:ShortcutKind.Exe,Target=dialog.FileName,WorkingDirectory=Path.GetDirectoryName(dialog.FileName),LaunchBehavior=game?LaunchBehavior.HideAndReturn:LaunchBehavior.KeepOpen};entries.Add(entry);await _libraryRepository.SaveAsync(entries);var target=game?_categories[2]:_categories[3];target.Items.Add(new XmbDisplayItem{Id=entry.Id,Title=entry.Name,Subtitle=game?"Manuel oyun":"Uygulama",Glyph=game?"\uE7FC":"\uE71D",IsGame=game,IsApplication=!game,Action=entry.Target,InstallDirectory=entry.WorkingDirectory});MessageBox.Show(this,"Öğe AllyShell kütüphanesine eklendi.","AllyShell");}
    private async Task MergePersistedLibraryAsync()
    {
        var entries = await _libraryRepository.LoadAsync();
        foreach (var entry in entries.Where(x => !x.IsHidden && !x.IsGameExecutableMissing()))
        {
            var steamId = SteamGameDiscovery.LinkedAppId(entry);
            var existing = _categories.SelectMany(x => x.Items).FirstOrDefault(x => x.Id == (steamId is null ? entry.Id : "steam-" + steamId));
            if (steamId is not null && existing is null) continue;
            if (existing is not null)
            {
                if (!string.IsNullOrWhiteSpace(entry.Artwork.Cover.Path)) existing.ImagePath = entry.Artwork.Cover.Path;
                if (!string.IsNullOrWhiteSpace(entry.Artwork.Hero.Path)) existing.BackgroundPath = entry.Artwork.Hero.Path;
                continue;
            }
            var target=entry.Category.Equals("Games",StringComparison.OrdinalIgnoreCase)?_categories[2]:_categories[3];
            target.Items.Add(new XmbDisplayItem{Id=entry.Id,Title=entry.Name,Subtitle=entry.Category.Equals("Games",StringComparison.OrdinalIgnoreCase)?"Manuel oyun":"Uygulama",Glyph=entry.Category.Equals("Games",StringComparison.OrdinalIgnoreCase)?"\uE7FC":"\uE71D",IsGame=entry.Category.Equals("Games",StringComparison.OrdinalIgnoreCase),IsApplication=!entry.Category.Equals("Games",StringComparison.OrdinalIgnoreCase),Action=entry.Target,InstallDirectory=entry.WorkingDirectory,ImagePath=entry.Artwork.Cover.Path??entry.Artwork.Icon.Path,BackgroundPath=entry.Artwork.Hero.Path});
        }
    }
    private void EnterSettingsMenu(List<XmbDisplayItem> next){var current=_categories[0].Items;_settingsHistory.Push((current.ToList(),_selectedItems[0]));current.Clear();current.AddRange(next);_selectedItems[0]=0;UpdateSelection(true);}
    private static List<XmbDisplayItem> CreateBackgroundMenu()=>[new(){Title="Arka plan efekti",Subtitle="Arka Plan",ImagePath=SystemIcon("menu_video.png"),Glyph="\uE91B",SettingKey="bg-effect"},new(){Title="Özel görsel seç",Subtitle="Arka Plan",ImagePath=SystemIcon("image.png"),Glyph="\uEB9F",SettingKey="bg-custom-image"},new(){Title="Dalga rengi",Subtitle="Arka Plan",ImagePath=SystemIcon("menu_ui.png"),Glyph="\uE790",SettingKey="bg-color"},new(){Title="Dalga sayısı",Subtitle="Arka Plan",Glyph="\uE9D9",SettingKey="bg-count"},new(){Title="Yüzey genişliği",Subtitle="Arka Plan",Glyph="\uE8A9",SettingKey="bg-thickness"},new(){Title="Dalga şeffaflığı",Subtitle="Arka Plan",Glyph="\uE793",SettingKey="bg-opacity"},new(){Title="Animasyon hızı",Subtitle="Arka Plan",Glyph="\uE823",SettingKey="bg-speed"},new(){Title="Dalga yüksekliği",Subtitle="Arka Plan",Glyph="\uE74A",SettingKey="bg-height"},new(){Title="Yüzey parlaklığı",Subtitle="Arka Plan",Glyph="\uE706",SettingKey="bg-brightness"},new(){Title="Kenar yumuşaklığı",Subtitle="Arka Plan",Glyph="\uE793",SettingKey="bg-edge"},new(){Title="Perspektif derinliği",Subtitle="Arka Plan",Glyph="\uE7F8",SettingKey="bg-depth"},new(){Title="Parçacıkları göster",Subtitle="Arka Plan",Glyph="\uE7C5",SettingKey="bg-particles"},new(){Title="Parçacık yoğunluğu",Subtitle="Arka Plan",Glyph="\uECA5",SettingKey="bg-density"},new(){Title="Parçacık parlaklığı",Subtitle="Arka Plan",Glyph="\uE706",SettingKey="bg-particle-brightness"},new(){Title="Tema rengini otomatik kullan",Subtitle="Arka Plan",Glyph="\uE790",SettingKey="bg-auto-theme"},new(){Title="Dinamik oyun arka planları",Subtitle="Arka Plan",Glyph="\uE91B",SettingKey="bg-dynamic"},new(){Title="FPS limiti",Subtitle="Arka Plan",Glyph="\uE7C1",SettingKey="bg-fps"},new(){Title="Varsayılanlara dön",Subtitle="Arka Plan",ImagePath=SystemIcon("undo.png"),Glyph="\uE777",SettingKey="bg-reset"}];
    private void OpenThemeSelector(){var original=_committedTheme;OpenSelector("Renk",ThemeService.BuiltIns.Select(t=>new SelectorOption(t.Name,t.Background,t)).ToList(),o=>ApplyTheme((AllyTheme)o.Value),async o=>{_committedTheme=(AllyTheme)o.Value;ApplyTheme(_committedTheme);await ThemeService.SaveAsync(_committedTheme);await BackgroundSettingsStore.SaveAsync(_backgroundSettings);},()=>ApplyTheme(original));}
    private void OpenBackgroundSelector(string key)
    {
        var original=CloneBackground(_backgroundSettings);List<SelectorOption> options;Func<SelectorOption,bool> apply;
        switch(key){case "bg-effect":options=Enum.GetValues<BackgroundEffect>().Select(x=>new SelectorOption(x.ToString(),"#55606F",x)).ToList();apply=o=>{_backgroundSettings.Effect=(BackgroundEffect)o.Value;return true;};break;case "bg-color":options=ThemeService.BuiltIns.Select(x=>new SelectorOption(x.Name,x.ActiveIcon,x.ActiveIcon)).ToList();apply=o=>{_backgroundSettings.WaveColor=(string)o.Value;_backgroundSettings.UseThemeColor=false;return true;};break;case "bg-count":options=Enumerable.Range(1,7).Select(x=>new SelectorOption(x.ToString(),"#55606F",x)).ToList();apply=o=>{_backgroundSettings.WaveCount=(int)o.Value;return true;};break;case "bg-thickness":options=new[]{20,30,42,56,72}.Select(x=>new SelectorOption(x.ToString(),"#55606F",(double)x)).ToList();apply=o=>{_backgroundSettings.WaveThickness=(double)o.Value;return true;};break;case "bg-opacity":options=new[]{.10,.15,.20,.30,.40}.Select(x=>new SelectorOption($"{x:P0}","#55606F",x)).ToList();apply=o=>{_backgroundSettings.WaveOpacity=(double)o.Value;return true;};break;case "bg-speed":options=new[]{.5,.75,1d,1.25,1.5}.Select(x=>new SelectorOption($"{x:0.##}×","#55606F",x)).ToList();apply=o=>{_backgroundSettings.AnimationSpeed=(double)o.Value;return true;};break;case "bg-height":options=new[]{36,54,72,96,120}.Select(x=>new SelectorOption(x.ToString(),"#55606F",(double)x)).ToList();apply=o=>{_backgroundSettings.WaveHeight=(double)o.Value;return true;};break;case "bg-brightness":options=new[]{.5,.75,1d,1.25,1.5}.Select(x=>new SelectorOption($"{x:0.##}×","#55606F",x)).ToList();apply=o=>{_backgroundSettings.SurfaceBrightness=(double)o.Value;return true;};break;case "bg-edge":options=new[]{.25,.45,.65,.8,1d}.Select(x=>new SelectorOption($"{x:P0}","#55606F",x)).ToList();apply=o=>{_backgroundSettings.EdgeSoftness=(double)o.Value;return true;};break;case "bg-depth":options=new[]{.4,.7,1d,1.3,1.6}.Select(x=>new SelectorOption($"{x:0.##}×","#55606F",x)).ToList();apply=o=>{_backgroundSettings.PerspectiveDepth=(double)o.Value;return true;};break;case "bg-density":options=new[]{0,12,28,48,72}.Select(x=>new SelectorOption(x.ToString(),"#55606F",x)).ToList();apply=o=>{_backgroundSettings.ParticleDensity=(int)o.Value;return true;};break;case "bg-particle-brightness":options=new[]{.4,.7,1d,1.3,1.6}.Select(x=>new SelectorOption($"{x:0.##}×","#55606F",x)).ToList();apply=o=>{_backgroundSettings.ParticleBrightness=(double)o.Value;return true;};break;case "bg-fps":options=new[]{15,30,60}.Select(x=>new SelectorOption(x.ToString(),"#55606F",x)).ToList();apply=o=>{_backgroundSettings.FpsLimit=(int)o.Value;return true;};break;case "bg-particles":options=BoolOptions();apply=o=>{_backgroundSettings.ShowParticles=(bool)o.Value;return true;};break;case "bg-auto-theme":options=BoolOptions();apply=o=>{_backgroundSettings.UseThemeColor=(bool)o.Value;if(_backgroundSettings.UseThemeColor){_backgroundSettings.ThemeColor=_committedTheme.Background;_backgroundSettings.WaveColor=_committedTheme.ActiveIcon;}return true;};break;default:options=BoolOptions();apply=o=>{_backgroundSettings.ShowDynamicGameBackgrounds=(bool)o.Value;return true;};break;}
        OpenSelector(CreateBackgroundMenu().First(x=>x.SettingKey==key).Title,options,o=>{apply(o);RefreshBackgroundSurface();},async o=>{apply(o);RefreshBackgroundSurface();await BackgroundSettingsStore.SaveAsync(_backgroundSettings);},()=>{_backgroundSettings=original;RefreshBackgroundSurface();});
    }
    private void OpenSoundSelector(string key)
    {
        if(key=="sound-package"){OpenSelector("Ses paketi",[new("XMB","#88CFFF","XMB"),new("Önceki WAV paketi","#D9DEE5","Default")],_=>{},async o=>await ApplySoundPackageAsync((string)o.Value),()=>{});return;}
        if(key=="sound-music"){var original=_settings.MusicEnabled;OpenSelector("Menü müziği",BoolOptions(),o=>{_settings.MusicEnabled=(bool)o.Value;_sound?.ApplySettings(_settings);},async o=>{_settings.MusicEnabled=(bool)o.Value;_sound?.ApplySettings(_settings);await SaveSoundSettingsAsync();},()=>{_settings.MusicEnabled=original;_sound?.ApplySettings(_settings);});return;}
        var originalVolume=_settings.MusicVolume;var options=new[]{.1,.2,.25,.35,.5,.7,1d}.Select(x=>new SelectorOption($"{x:P0}","#55606F",x)).ToList();OpenSelector("Müzik seviyesi",options,o=>{_settings.MusicVolume=(double)o.Value;_sound?.ApplySettings(_settings);},async o=>{_settings.MusicVolume=(double)o.Value;_sound?.ApplySettings(_settings);await SaveSoundSettingsAsync();},()=>{_settings.MusicVolume=originalVolume;_sound?.ApplySettings(_settings);});
    }
    private async Task ApplySoundPackageAsync(string package)
    {
        var manifest=await SoundSettings.LoadPackageManifestAsync(Path.Combine(AppContext.BaseDirectory,"Assets","Sounds",package,"soundpack.json"));if(manifest is null)return;manifest.Enabled=_settings.Enabled;manifest.Volume=_settings.Volume;manifest.MusicEnabled=_settings.MusicEnabled;manifest.MusicVolume=_settings.MusicVolume;_settings=manifest;_sound?.Dispose();_sound=new MenuSoundService(_settings,Path.Combine(AppContext.BaseDirectory,"Assets","Sounds",package));_sound.StartMusic();await SaveSoundSettingsAsync();
    }
    private Task SaveSoundSettingsAsync()=>_settings.SaveAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AllyShell","settings.json"));
    private static List<SelectorOption> BoolOptions()=>[new("Açık","#4AA36B",true),new("Kapalı","#59606A",false)];
    private void OpenSelector(string title,List<SelectorOption> options,Action<SelectorOption> preview,Action<SelectorOption> commit,Action cancel){_selectorOpen=true;_selectorPreview=preview;_selectorCommit=commit;_selectorCancel=cancel;AppearanceSelectorTitle.Text=title;AppearanceOptions.ItemsSource=options;AppearanceOptions.SelectedIndex=0;AppearanceSelector.Visibility=Visibility.Visible;AppearanceSelectorTransform.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(0,TimeSpan.FromMilliseconds(180)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}},HandoffBehavior.SnapshotAndReplace);preview(options[0]);HintBar.SetHints(("DPad","Seç"),("A","Uygula"),("B","Geri"));}
    private void HandleSelectorInput(string button){if(button=="DPadUp"&&AppearanceOptions.SelectedIndex>0){AppearanceOptions.SelectedIndex--;PreviewSelector();_sound?.Play(AudioEvent.VerticalMove);}else if(button=="DPadDown"&&AppearanceOptions.SelectedIndex<AppearanceOptions.Items.Count-1){AppearanceOptions.SelectedIndex++;PreviewSelector();_sound?.Play(AudioEvent.VerticalMove);}else if(button=="A"&&AppearanceOptions.SelectedItem is SelectorOption option){_selectorCommit?.Invoke(option);CloseSelector(false);_sound?.Play(AudioEvent.Confirm);}else if(button is "B" or "Back"){_selectorCancel?.Invoke();CloseSelector(false);_sound?.Play(AudioEvent.Back);}}
    private void PreviewSelector(){if(AppearanceOptions.SelectedItem is SelectorOption option)_selectorPreview?.Invoke(option);}
    private void CloseSelector(bool cancel){if(cancel)_selectorCancel?.Invoke();_selectorOpen=false;var animation=new DoubleAnimation(330,TimeSpan.FromMilliseconds(180)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}};animation.Completed+=(_,_)=>AppearanceSelector.Visibility=Visibility.Collapsed;AppearanceSelectorTransform.BeginAnimation(TranslateTransform.XProperty,animation,HandoffBehavior.SnapshotAndReplace);ShowMainHints();}
    private static BackgroundSettings CloneBackground(BackgroundSettings s)=>new(){Effect=s.Effect,ThemeColor=s.ThemeColor,WaveColor=s.WaveColor,WaveCount=s.WaveCount,WaveThickness=s.WaveThickness,WaveOpacity=s.WaveOpacity,AnimationSpeed=s.AnimationSpeed,WaveHeight=s.WaveHeight,SurfaceBrightness=s.SurfaceBrightness,EdgeSoftness=s.EdgeSoftness,PerspectiveDepth=s.PerspectiveDepth,ShowParticles=s.ShowParticles,ParticleDensity=s.ParticleDensity,ParticleBrightness=s.ParticleBrightness,UseThemeColor=s.UseThemeColor,ShowDynamicGameBackgrounds=s.ShowDynamicGameBackgrounds,FpsLimit=s.FpsLimit,CustomImagePath=s.CustomImagePath};
    private void RefreshBackgroundSurface(){AnimatedBackground.Settings=_backgroundSettings;var imagePath=_backgroundSettings.Effect switch{BackgroundEffect.CustomImage=>_backgroundSettings.CustomImagePath,BackgroundEffect.XmbImage=>Path.Combine(AppContext.BaseDirectory,"Assets","Backgrounds","XMB","bg.png"),_=>null};var custom=LoadBitmap(imagePath);CustomBackgroundImage.Source=custom;CustomBackgroundImage.Opacity=custom is null?0:1;}
    private async Task SelectCustomBackgroundAsync(){var dialog=new OpenFileDialog{Filter="Görseller|*.png;*.jpg;*.jpeg;*.webp;*.bmp"};if(dialog.ShowDialog(this)!=true)return;var path=await _libraryRepository.ImportArtworkAsync("theme",dialog.FileName,"background");_backgroundSettings.CustomImagePath=path;_backgroundSettings.Effect=BackgroundEffect.CustomImage;RefreshBackgroundSurface();await BackgroundSettingsStore.SaveAsync(_backgroundSettings);}
    private sealed record SelectorOption(string Title,string Color,object Value);
    private sealed record ContextAction(string Title,Action Execute);

    protected override void OnClosed(EventArgs e)
    {
        DisposeTray();
        SetExternalInput(false);
        CloseYouTube(notify: false);
        _backgroundCts?.Cancel();
        _padCts.Cancel();
        _sound?.Dispose();
        _steamGridDb.Dispose();
        base.OnClosed(e);
    }
}
