using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using AllyShell.Core.Data;
using Microsoft.Web.WebView2.Core;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace AllyShell.UI;

public partial class MainWindow
{
    private Forms.NotifyIcon? _tray;
    private TrayNotice? _trayNotice;
    private GameImportWindow? _gameImport;
    private bool _gamesChanged;

    internal void ShowGameImport()
    {
        if (AllowExit) return;
        HideShell();
        if (_gameImport == null)
        {
            _gameImport = new GameImportWindow(this);
            _gameImport.Closed += (_, _) => _gameImport = null;
            _gameImport.Show();
        }
        _gameImport.WindowState = WindowState.Normal;
        _gameImport.Activate();
    }

    internal void GameFilesAdded()
    {
        _gamesChanged = true;
        if (!_inTray) RefreshImportedGames();
    }

    private void RefreshImportedGames()
    {
        if (!_gamesChanged || _webBridge == null) return;
        _gamesChanged = false;
        _ = _webBridge.EmitAsync("games-updated");
    }
    private bool _inTray, _startMinimized;
    private bool _closeToTray = true, _guideShell = true;
    private bool _armouryHome = true;
    private ArmouryButtons? _armouryButtons;
    internal bool AllowExit { get; set; }

    internal void ApplyTraySettings(JsonObject root)
    {
        _startMinimized = root["behavior"]?["startMinimized"]?.GetValue<bool>() ?? false;
        _closeToTray = root["behavior"]?["closeToTray"]?.GetValue<bool>() ?? true;
        _guideShell = root["input"]?["guideShell"]?.GetValue<bool>() ?? true;
        _armouryHome = root["input"]?["armouryHome"]?.GetValue<bool>() ?? true;
        _armouryButtons?.Enable(_armouryHome);
    }

    internal void InitializeTray(bool forceTray, bool afterUpdate = false)
    {
        try
        {
            var path = Path.Combine(AllyShellPaths.Root, "frontend-settings.json");
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject settings)
            {
                ApplyTraySettings(settings);
                SelectGamepad(settings["input"]?["controllerId"]?.GetValue<string>());
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("AllyShell’i aç", null, (_, _) => ShowShell());
        menu.Items.Add("Oyunlara ekle…", null, (_, _) => ShowGameImport());
        menu.Items.Add("Tamamen çık", null, (_, _) => { AllowExit = true; Application.Current.Shutdown(); });
        _tray = new Forms.NotifyIcon
        {
            Icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? Drawing.SystemIcons.Application,
            Text = "AllyShell", ContextMenuStrip = menu, Visible = true
        };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowShell(); };
        _inTray = forceTray || (_startMinimized && !afterUpdate);
        _armouryButtons = new ArmouryButtons(
            () => { if (_armouryHome) ArmouryHome(); },
            message => _webBridge?.LogGamepad(message));
        _armouryButtons.Enable(_armouryHome);
        StartController();
        _pad!.BackgroundMode = _inTray;
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && !_externalInputSuspended) HideShell();
        };
        if (!_inTray) Show();
        else
        {
            _trayNotice = new TrayNotice(_tray.Icon!, _guideShell, ShowShell);
            _trayNotice.Closed += (_, _) => _trayNotice = null;
            _trayNotice.Show();
        }
    }

    private void ShowShellFromGuide()
    {
        var now = Environment.TickCount64;
        if (!_guideShell || now < _nextGuidePress) return;
        _nextGuidePress = now + 250;
        ShowShell();
    }

    internal void ShowShell()
    {
        if (AllowExit || !IsEnabled) return;
        _trayNotice?.Close();
        if (_externalInputSuspended)
        {
            _webBridge?.ReturnFromProgram();
            return;
        }
        var window = new WindowInteropHelper(this);
        var foreground = HomeNative.GetForegroundWindow();
        if (IsVisible && WindowState != WindowState.Minimized && foreground == window.Handle) return;

        var resume = _inTray;
        _inTray = false;
        if (_pad != null) _pad.BackgroundMode = false;
        WindowState = WindowState.Maximized;
        if (!IsVisible) Show();
        if (resume && XmbWebView.CoreWebView2 is { } core)
        {
            SetMemoryTarget(core, CoreWebView2MemoryUsageTargetLevel.Normal);
            core.Resume();
            if (_webBridge != null) _ = _webBridge.EmitAsync("tray-state", false);
            RefreshImportedGames();
        }
        var hwnd = window.Handle;
        if (HomeNative.GetForegroundWindow() != hwnd) HomeNative.SetForegroundWindow(hwnd);
        // WPF can report IsActive during restoration while another app is still in front.
        Dispatcher.InvokeAsync(() =>
        {
            if (AllowExit || _inTray || _externalInputSuspended || !IsVisible || !IsEnabled ||
                WindowState == WindowState.Minimized) return;
            var current = HomeNative.GetForegroundWindow();
            if (current != hwnd)
            {
                // Don't steal focus if the user has already switched to a different window.
                if (current != 0 && current != foreground) return;
                // Raise once without leaving AllyShell pinned above other applications.
                if (!Topmost)
                {
                    Topmost = true;
                    Topmost = false;
                }
                ActivateShell(hwnd, current);
            }
            FocusShellContent();
        }, DispatcherPriority.Loaded);
    }

    private static void ActivateShell(nint hwnd, nint foreground)
    {
        if (HomeNative.SetForegroundWindow(hwnd) || foreground == 0 ||
            HomeNative.GetForegroundWindow() != foreground) return;

        // A controller press doesn't always grant Windows foreground activation.
        // Only share input queues for this call, and skip unresponsive windows.
        uint ours = HomeNative.GetWindowThreadProcessId(hwnd, out _);
        uint theirs = HomeNative.GetWindowThreadProcessId(foreground, out _);
        if (theirs == 0 || theirs == ours ||
            SendMessageTimeout(foreground, 0, 0, 0, 0x0002, 60, out _) == 0 ||
            HomeNative.GetForegroundWindow() != foreground ||
            !AttachThreadInput(ours, theirs, true)) return;
        try { HomeNative.SetForegroundWindow(hwnd); }
        finally { AttachThreadInput(ours, theirs, false); }
    }

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint hwnd, uint message, nint w, nint l,
        uint flags, uint timeout, out nuint result);

    private void FocusShellContent()
    {
        if (_youtube != null) { EnableYouTubePointer(); _youtube.Focus(); }
        else if (_webFrontendReady) XmbWebView.Focus();
    }

    private void HideShell()
    {
        if (_inTray || _externalInputSuspended || _tray == null) return;
        _inTray = true;
        if (_pad != null) _pad.BackgroundMode = true;
        DisableYouTubePointer();
        Hide();
        SuspendFrontend();
    }

    private static void SetMemoryTarget(CoreWebView2 core, CoreWebView2MemoryUsageTargetLevel level)
    {
        try { core.MemoryUsageTargetLevel = level; }
        catch (NotImplementedException) { } // Older WebView2 runtime.
    }

    private async void SuspendFrontend()
    {
        try
        {
            // Let WPF propagate visibility to the WebView2 controller first.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (!_inTray || !_webFrontendReady || XmbWebView.CoreWebView2 is not { } core) return;
            SetMemoryTarget(core, CoreWebView2MemoryUsageTargetLevel.Low);
            if (_webBridge != null) await _webBridge.EmitAsync("tray-state", true);
            // Give the page a chance to pause previews before freezing its scripts.
            await Task.Delay(120);
            if (_inTray && !AllowExit && await core.TrySuspendAsync() && !_inTray) core.Resume();
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowExit && _closeToTray && _tray != null && !_externalInputSuspended)
        {
            e.Cancel = true;
            HideShell();
        }
        base.OnClosing(e);
    }

    internal void StopArmouryButtons()
    {
        _armouryButtons?.Dispose();
        _armouryButtons = null;
    }

    private void DisposeTray()
    {
        AllowExit = true;
        _trayNotice?.Close();
        StopArmouryButtons();
        if (_tray == null) return;
        _tray.Visible = false;
        _tray.ContextMenuStrip?.Dispose();
        _tray.Icon?.Dispose();
        _tray.Dispose();
        _tray = null;
    }
}

