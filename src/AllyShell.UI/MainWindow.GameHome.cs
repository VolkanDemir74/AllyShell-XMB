using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AllyShell.UI;

public partial class MainWindow
{
    internal bool GuideHomeEnabled { get; set; } = true;
    private long _nextGuidePress;
    private GameHomeWindow? _home;
    private HwndSource? _homeSource;
    private const int HomeHotKey = 0x414C;
    private readonly DispatcherTimer _gameFocus = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private nint _lastGameWindow;
    private long _launchStarted;
    private bool ShellHasForeground => !_inTray && IsVisible && IsEnabled && IsActive &&
        WindowState != WindowState.Minimized && HomeNative.GetForegroundWindow() == new WindowInteropHelper(this).Handle;
    internal bool CanLaunchFromShell => !_externalInputSuspended && ShellHasForeground;
    internal bool GameOwnsInput => _externalInputSuspended;

    // The game may have exited while the user was working in another app.
    // Restore the XMB state in all cases, but leave that app in front.
    internal bool CanActivateAfterGame()
    {
        if (_inTray || AllowExit) return false;
        var front = HomeNative.GetForegroundWindow();
        return front == 0 || front == _lastGameWindow || front == HomeNative.GetShellWindow() ||
            front == new WindowInteropHelper(this).Handle ||
            (_home != null && front == new WindowInteropHelper(_home).Handle);
    }

    private bool IsTrackedWindow(nint handle) => handle != 0 &&
        HomeNative.GetWindowThreadProcessId(handle, out var pid) != 0 && _webBridge?.IsHomeTarget(pid) == true;

    // Window focus and the lifetime of a game are separate. A Steam splash
    // disappearing must not wake the XMB before the game has had focus.
    private void CheckGameFocus(object? sender, EventArgs e)
    {
        if (_home != null || _webBridge?.HomeAvailable != true) return;
        var foreground = HomeNative.GetForegroundWindow();
        if (IsTrackedWindow(foreground))
        {
            _lastGameWindow = foreground;
            SwitchGameInput(true);
        }
        // A launcher can fail or reuse an existing process. Do not leave a
        // foreground XMB black for the entire process discovery timeout.
        else if (ShellHasForeground && (_lastGameWindow != 0 || Environment.TickCount64 - _launchStarted >= 6000))
            SwitchGameInput(false);
    }

    private void SwitchGameInput(bool playing)
    {
        if (_externalInputSuspended == playing) return;
        _padPresses.Clear();
        _externalInputSuspended = playing;
        if (!playing) FocusShellContent();
        _ = _webBridge?.EmitAsync("external-state", new { running = playing });
    }

    internal bool ResumeTrackedGame()
    {
        if (!CanLaunchFromShell || !IsTrackedWindow(_lastGameWindow)) return false;
        if (HomeNative.IsIconic(_lastGameWindow)) HomeNative.ShowWindow(_lastGameWindow, 9); // SW_RESTORE
        if (HomeNative.GetForegroundWindow() != _lastGameWindow && !HomeNative.SetForegroundWindow(_lastGameWindow)) return false;
        SwitchGameInput(true);
        return true;
    }

    private void SetExternalInput(bool suspended)
    {
        _externalInputSuspended = suspended;
        _padPresses.Clear();
        _nextGuidePress = 0;
        _gameFocus.Stop();
        _gameFocus.Tick -= CheckGameFocus;
        _lastGameWindow = 0;
        if (!suspended)
        {
            _home?.Close();
            if (_homeSource != null)
            {
                HomeNative.UnregisterHotKey(_homeSource.Handle, HomeHotKey);
                _homeSource.RemoveHook(HomeHook);
                _homeSource = null;
            }
            return;
        }
        if (_webBridge?.HomeAvailable == true)
        {
            _launchStarted = Environment.TickCount64;
            _gameFocus.Tick += CheckGameFocus;
            _gameFocus.Start();
        }
        // Ctrl + Alt + Home, no repeat. Leave existing system bindings alone.
        if ((_webBridge?.HomeAvailable == true || _webBridge?.WebAppActive == true) &&
            _homeSource == null && PresentationSource.FromVisual(this) is HwndSource source &&
            HomeNative.RegisterHotKey(source.Handle, HomeHotKey, 0x4003, 0x24))
        {
            _homeSource = source;
            source.AddHook(HomeHook);
        }
    }

    private nint HomeHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == HomeHotKey)
        {
            handled = true;
            ToggleHome();
        }
        return 0;
    }

    private void HandleHomePad(string button)
    {
        if (button == "Guide")
        {
            if (_webBridge?.HomeAvailable != true && _webBridge?.WebAppActive != true)
            {
                if (_guideShell) _webBridge?.ReturnFromProgram();
                return;
            }
            // A virtual pad can report the same press slightly later.
            var now = Environment.TickCount64;
            if (!GuideHomeEnabled || now < _nextGuidePress) return;
            _nextGuidePress = now + 250;
            ToggleHome();
            return;
        }
        if (_home is { } menu && HomeNative.GetForegroundWindow() == new WindowInteropHelper(menu).Handle)
            menu.HandleButton(button);
    }

    private void ArmouryHome()
    {
        if (AllowExit || !IsEnabled) return;
        // The dedicated ASUS button has its own setting, independent of Xbox/PS.
        if (_home != null || _webBridge?.WebAppActive == true || IsTrackedWindow(HomeNative.GetForegroundWindow()))
            ToggleHome();
        else if (_webBridge?.HomeAvailable == true)
        {
            SwitchGameInput(false);
            ShowShell();
        }
        else if (_externalInputSuspended) _webBridge?.ReturnFromProgram();
        else ShowShell();
    }

    private void ToggleHome()
    {
        if (_home != null) { _home.ResumeGame(); return; }
        var target = HomeNative.GetForegroundWindow();
        if (target == 0 || HomeNative.GetWindowThreadProcessId(target, out var pid) == 0) return;
        var webApp = _webBridge?.WebAppActive == true;
        bool ValidTarget() => webApp ? _webBridge?.IsWebAppWindow(target, pid) == true : _webBridge?.IsHomeTarget(pid) == true;
        if (!ValidTarget())
        {
            if (webApp) _webBridge?.ReturnFromProgram();
            return;
        }
        if (!webApp)
        {
            _lastGameWindow = target;
            SwitchGameInput(true);
        }

        var menu = _home = new GameHomeWindow(webApp);
        menu.SourceInitialized += (_, _) =>
        {
            var monitor = new HomeNative.MonitorInfo { Size = Marshal.SizeOf<HomeNative.MonitorInfo>() };
            if (HomeNative.GetMonitorInfo(HomeNative.MonitorFromWindow(target, 2), ref monitor))
            {
                var r = monitor.Bounds;
                HomeNative.SetWindowPos(new WindowInteropHelper(menu).Handle, -1, r.Left, r.Top,
                    r.Right - r.Left, r.Bottom - r.Top, 0x0010);
            }
        };
        menu.Closed += (_, _) =>
        {
            _home = null;
            // Never act on another foreground app or a reused window handle.
            if (menu.Choice == HomeChoice.Dismiss || !_externalInputSuspended ||
                HomeNative.GetWindowThreadProcessId(target, out var current) == 0 ||
                current != pid || !ValidTarget()) return;
            if (menu.Choice == HomeChoice.ReturnToShell) { _webBridge?.ReturnFromProgram(); return; }
            HomeNative.SetForegroundWindow(target);
            if (menu.Choice == HomeChoice.RequestExit)
                HomeNative.PostMessage(target, 0x0010, 0, 0); // WM_CLOSE, let the game handle saves/prompts.
        };
        menu.Show();
        menu.Activate();
        if (HomeNative.GetForegroundWindow() == target)
            ActivateShell(new WindowInteropHelper(menu).Handle, target);
    }

    private static class HomeNative
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] internal struct MonitorInfo { public int Size; public Rect Bounds, Work; public int Flags; }
        [DllImport("user32.dll")] internal static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(nint hwnd, int id);
        [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern nint GetShellWindow();
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint hwnd);
        [DllImport("user32.dll")] internal static extern bool IsIconic(nint hwnd);
        [DllImport("user32.dll")] internal static extern bool ShowWindow(nint hwnd, int command);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
        [DllImport("user32.dll")] internal static extern bool PostMessage(nint hwnd, uint message, nint w, nint l);
        [DllImport("user32.dll")] internal static extern nint MonitorFromWindow(nint hwnd, uint flags);
        [DllImport("user32.dll")] internal static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    }
}
