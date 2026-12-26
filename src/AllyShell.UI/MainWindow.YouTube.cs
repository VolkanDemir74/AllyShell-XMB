using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AllyShell.UI;

public partial class MainWindow
{
    private const string YouTubeHome = "https://www.youtube.com/";
    private WebView2? _youtube;
    private bool _youtubeSearching;

    internal void OpenYouTube()
    {
        if (_youtube is not null) return;
        var view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(15, 15, 15) };
        _youtube = view;
        YouTubeSurface.Children.Add(view);
        XmbWebView.Visibility = Visibility.Hidden;
        YouTubeHost.Visibility = Visibility.Visible;
        _ = InitializeYouTubeAsync(view);
    }

    private async Task InitializeYouTubeAsync(WebView2 view)
    {
        try
        {
            // Never give remote pages the launcher's bridge, virtual hosts or local profile.
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AllyShell", "YouTube");
            var env = await CoreWebView2Environment.CreateAsync(null, profile);
            if (_youtube != view) return;
            await view.EnsureCoreWebView2Async(env);
            if (_youtube != view) return;
            var core = view.CoreWebView2;
            core.IsMuted = !_audioActive;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                    uri.Host is not ("www.youtube.com" or "youtube.com" or "consent.youtube.com" or "consent.google.com" or "accounts.google.com"))
                    e.Cancel = true;
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (_youtube == view && !e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    CloseYouTube($"YouTube could not load ({e.WebErrorStatus}). Try Options > Open in Browser.");
            };
            core.ContainsFullScreenElementChanged += (_, _) =>
            {
                if (_youtube == view)
                    YouTubeBar.Visibility = core.ContainsFullScreenElement ? Visibility.Collapsed : Visibility.Visible;
            };
            var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
                "Assets", "Frontend", "MaXMB", "js", "youtube-pad.js"));
            if (_youtube != view) return;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            if (_youtube != view) return;
            view.Focus();
            EnableYouTubePointer();
            core.Navigate(YouTubeHome);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            if (_youtube == view) CloseYouTube("YouTube could not start. Try Options > Open in Browser.");
        }
    }

    private bool RouteYouTubePad(string button)
    {
        if (_youtube is not { } view || _youtubeSearching) return false;
        if (IsActive) HandleYouTubeButton(view, button);
        return true;
    }

    private void HandleYouTubeButton(WebView2 view, string button)
    {
        if (button == "Start") { CloseYouTube(); return; }
        if (view.CoreWebView2 is not { } core || button == "Back") return;
        if (button is "LT" or "RT")
        {
            if (TryGetYouTubePoint(view, out var point))
                _ = ClickYouTubeAsync(view, point, button == "RT");
            return;
        }
        if (button == "B" && !core.ContainsFullScreenElement)
        {
            if (core.CanGoBack) core.GoBack();
        }
        else if (button == "Y") BeginYouTubeSearch();
        else if (MapPadButton(button) is { } action) _ = SendYouTubeActionAsync(view, action);
    }

    private async Task SendYouTubeActionAsync(WebView2 view, string action)
    {
        try
        {
            if (action == "back") { await view.ExecuteScriptAsync("document.exitFullscreen()"); return; }
            var result = await view.ExecuteScriptAsync($"window.__allyYouTubePad?.({JsonSerializer.Serialize(action)})");
            if (_youtube != view) return;
            if (result == "\"search\"") BeginYouTubeSearch();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Debug.WriteLine(ex);
        }
    }

    private void YouTubeSearchClick(object sender, RoutedEventArgs e) => BeginYouTubeSearch();
    private void YouTubeExitClick(object sender, RoutedEventArgs e) => CloseYouTube();

    private void BeginYouTubeSearch()
    {
        if (_youtube?.CoreWebView2 is not { } core || _youtubeSearching || _webBridge is null) return;
        _youtubeSearching = true;
        DisableYouTubePointer();
        core.IsMuted = true;
        YouTubeHost.Visibility = Visibility.Collapsed;
        XmbWebView.Visibility = Visibility.Visible;
        XmbWebView.Focus();
        _ = _webBridge.EmitAsync("youtube-search");
    }

    internal void FinishYouTubeSearch(string? query)
    {
        if (!_youtubeSearching || _youtube?.CoreWebView2 is not { } core) return;
        _youtubeSearching = false;
        XmbWebView.Visibility = Visibility.Hidden;
        YouTubeHost.Visibility = Visibility.Visible;
        _youtube.Focus();
        EnableYouTubePointer();
        if (!string.IsNullOrWhiteSpace(query))
            core.Navigate(YouTubeHome + "results?search_query=" + Uri.EscapeDataString(query));
        core.IsMuted = !_audioActive;
    }

    private void CloseYouTube(string? error = null, bool notify = true)
    {
        if (_youtube is not { } view) return;
        DisableYouTubePointer();
        _youtube = null;
        _youtubeSearching = false;
        YouTubeSurface.Children.Remove(view);
        view.Dispose();
        if (!notify) return;
        YouTubeHost.Visibility = Visibility.Collapsed;
        YouTubeBar.Visibility = Visibility.Visible;
        XmbWebView.Visibility = Visibility.Visible;
        XmbWebView.Focus();
        _ = _webBridge?.EmitAsync("youtube-closed", new { error });
    }
}
