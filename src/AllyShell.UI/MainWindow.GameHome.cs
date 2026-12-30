using System.Runtime.InteropServices;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AllyShell.UI;

public partial class MainWindow
{
    internal bool GuideHomeEnabled { get; set; } = true;
    private long _nextGuidePress;
    private long _pendingArmouryUntil;
    private GameHomeWindow? _home;
    private int _homeGeneration;
    private HwndSource? _homeSource;
    private const int HomeHotKey = 0x414C;
    private readonly DispatcherTimer _gameFocus = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private nint _lastGameWindow;
    private nint _homeTarget;
    private long _resumeUntil;
    private long _launchDeadline;
    private long _nextLaunchFocus;
    private long _windowSince;
    private bool _gameWasVisible;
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

    private bool IsTrackedWindow(nint handle) => handle != 0 && HomeNative.IsWindowVisible(handle) &&
        HomeNative.GetWindowThreadProcessId(handle, out var pid) != 0 && _webBridge?.IsHomeTarget(pid) == true;

    // Window focus and the lifetime of a game are separate. A Steam splash
    // disappearing must not wake the XMB before the game has had focus.
    private void CheckGameFocus(object? sender, EventArgs e)
    {
        if (_home != null || _webBridge?.HomeAvailable != true) return;
        var foreground = HomeNative.GetForegroundWindow();
        var now = Environment.TickCount64;
        if (IsTrackedWindow(foreground))
        {
            if (_lastGameWindow != foreground) _windowSince = now;
            // Keep the artwork behind a temporary splash until focus has settled.
            if (!_gameWasVisible && now - _windowSince >= 3000)
            {
                _gameWasVisible = true;
                _ = _webBridge.EmitAsync("game-window-ready");
            }
            _lastGameWindow = foreground;
            _resumeUntil = 0;
            SwitchGameInput(true);
            if (_pendingArmouryUntil != 0)
            {
                var pending = Environment.TickCount64 < _pendingArmouryUntil;
                _pendingArmouryUntil = 0;
                if (pending && _armouryHome) ToggleHome();
            }
        }
        else if (_externalInputSuspended)
        {
            var shellInFront = ShellHasForeground;
            // Some games create their main window behind the XMB. Retry only
            // during startup, and never pull focus from another application.
            if (!_gameWasVisible && now < _launchDeadline &&
                (shellInFront || foreground == 0 || foreground == HomeNative.GetShellWindow()) &&
                (!IsTrackedWindow(_lastGameWindow) || now - _windowSince < 1200))
            {
                if (now < _nextLaunchFocus) return;
                _nextLaunchFocus = now + 450;
                var target = _webBridge.FindGameWindow(forStartup: true);
                if (IsTrackedWindow(target) && HomeNative.GetForegroundWindow() == foreground)
                    RestoreTarget(target);
                return;
            }
            if (!shellInFront) return;
            // Steam may return focus to XMB several times during startup.
            // Only treat this as Alt+Tab after a live game window had focus.
            if (IsTrackedWindow(_lastGameWindow))
            {
                if (Environment.TickCount64 < _resumeUntil) RestoreTarget(_lastGameWindow);
                else SwitchGameInput(false);
            }
            else if (_gameWasVisible || Environment.TickCount64 >= _launchDeadline) SwitchGameInput(false);
        }
    }

    private void SwitchGameInput(bool playing)
    {
        if (_externalInputSuspended == playing) return;
        _padPresses.Clear();
        _externalInputSuspended = playing;
        if (!playing) FocusShellContent();
        _ = _webBridge?.EmitAsync("external-state", new { running = playing, activeGame = _webBridge.ActiveGameId });
    }

    internal bool ResumeTrackedGame()
    {
        if (!CanLaunchFromShell) return false;
        var target = IsTrackedWindow(_lastGameWindow) ? _lastGameWindow : _webBridge?.FindGameWindow() ?? 0;
        return FocusExistingGame(target);
    }

    internal bool FocusExistingGame(nint target)
    {
        if (!IsTrackedWindow(target)) return false;
        if (!_gameWasVisible) _ = _webBridge?.EmitAsync("game-window-ready");
        _lastGameWindow = target;
        _gameWasVisible = true;
        _resumeUntil = Environment.TickCount64 + 1200;
        SwitchGameInput(true);
        RestoreTarget(target);
        return true;
    }

    private static void RestoreTarget(nint target)
    {
        if (HomeNative.IsIconic(target)) HomeNative.ShowWindowAsync(target, 9); // SW_RESTORE
        var foreground = HomeNative.GetForegroundWindow();
        if (foreground != target) ActivateShell(target, foreground);
    }

    private void SetExternalInput(bool suspended)
    {
        _homeGeneration++;
        _externalInputSuspended = suspended;
        _padPresses.Clear();
        _nextGuidePress = 0;
        _pendingArmouryUntil = 0;
        _gameFocus.Stop();
        _gameFocus.Tick -= CheckGameFocus;
        _lastGameWindow = 0;
        _gameWasVisible = false;
        _nextLaunchFocus = 0;
        _resumeUntil = 0;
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
            _launchDeadline = Environment.TickCount64 + (long)_webBridge.GameLaunchTimeout.TotalMilliseconds;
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
            if (GuideHomeEnabled) ToggleControllerHome();
            return;
        }
        if (_home is { IsVisible: true } menu && HomeOwnsPad(menu))
            menu.HandleButton(button);
    }

    private bool HomeOwnsPad(GameHomeWindow menu)
    {
        // An exclusive fullscreen game may keep foreground ownership even
        // when the topmost HOME window is visible and accepting native input.
        var front = HomeNative.GetForegroundWindow();
        return front == new WindowInteropHelper(menu).Handle || front == _homeTarget;
    }

    private bool RecoverForegroundGame()
    {
        if (_externalInputSuspended || _webBridge == null || _webBridge.HomeAvailable) return false;
        var front = HomeNative.GetForegroundWindow();
        return front != 0 && HomeNative.GetWindowThreadProcessId(front, out var pid) != 0 &&
            _webBridge.TryRecoverGame(pid);
    }

    private void ArmouryHome()
    {
        if (AllowExit || !IsEnabled) return;
        // The dedicated ASUS button has its own setting, independent of Xbox/PS.
        if (_home != null || _webBridge?.WebAppActive == true || _webBridge?.HomeAvailable == true ||
            RecoverForegroundGame())
            ToggleControllerHome(armoury: true);
        else if (_externalInputSuspended) _webBridge?.ReturnFromProgram();
        else ShowShell();
    }

    private void ToggleControllerHome(bool armoury = false)
    {
        // A virtual Guide event and the ASUS event can describe one press.
        var now = Environment.TickCount64;
        if (now < _nextGuidePress) return;
        var previous = _home;
        ToggleHome(armoury);
        if (_home != previous) _nextGuidePress = now + 250;
    }

    private void ToggleHome(bool armoury = false)
    {
        _pendingArmouryUntil = 0;
        if (_home != null)
        {
            if (HomeOwnsPad(_home)) _home.ResumeGame();
            else _home.Close();
            return;
        }
        var target = HomeNative.GetForegroundWindow();
        var webApp = _webBridge?.WebAppActive == true;
        if (!webApp && !IsTrackedWindow(target))
        {
            // Focus may briefly be on the desktop or shell during a mode switch.
            // Never replace an unrecognized game with the XMB.
            if (target == 0 || target == HomeNative.GetShellWindow() || ShellHasForeground)
                target = IsTrackedWindow(_lastGameWindow) ? _lastGameWindow : _webBridge?.FindGameWindow() ?? 0;
            else target = 0;
            // A temporary overlay can take focus at the instant of the WMI event.
            // Retry only if the tracked game itself comes back to the foreground.
            if (target == 0 && armoury && _externalInputSuspended)
                _pendingArmouryUntil = Environment.TickCount64 + 1000;
            if (target == 0 && ShellHasForeground) SwitchGameInput(false);
        }
        if (target == 0 || HomeNative.GetWindowThreadProcessId(target, out var pid) == 0) return;
        ShowHome(target, pid, webApp);
    }

    private void ShowHome(nint target, int pid, bool webApp, Action<GameHomeWindow>? configureExit = null)
    {
        bool ValidTarget() => webApp ? _webBridge?.IsWebAppWindow(target, pid) == true : _webBridge?.IsHomeTarget(pid) == true;
        if (!ValidTarget())
        {
            if (webApp) _webBridge?.ReturnFromProgram();
            return;
        }
        if (!webApp)
        {
            _lastGameWindow = target;
            if (!_gameWasVisible) _ = _webBridge?.EmitAsync("game-window-ready");
            _gameWasVisible = true;
            SwitchGameInput(true);
        }

        _homeTarget = target;
        _padPresses.Clear();
        if (_pad != null) { _pad.BackgroundMode = false; _pad.HomeNavigation = true; }
        var menu = _home = new GameHomeWindow(webApp);
        var generation = ++_homeGeneration;
        configureExit?.Invoke(menu);
        // Deactivation alone is not dismissal: some games immediately retake
        // focus. Dismiss on an actual switch to another application instead.
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        var shownAt = Environment.TickCount64;
        watch.Tick += (_, _) =>
        {
            if (HomeOwnsPad(menu)) return;
            var front = HomeNative.GetForegroundWindow();
            if (Environment.TickCount64 - shownAt < 1000 &&
                (front == 0 || front == new WindowInteropHelper(this).Handle || front == HomeNative.GetShellWindow()))
            {
                ActivateShell(new WindowInteropHelper(menu).Handle, front);
                return;
            }
            menu.Close();
        };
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
        menu.Closing += (_, _) =>
        {
            watch.Stop();
            // Never act on another foreground app or a reused window handle.
            if (menu.Choice == HomeChoice.Dismiss || !_externalInputSuspended ||
                HomeNative.GetWindowThreadProcessId(target, out var current) == 0 ||
                current != pid || !ValidTarget()) return;
            if (menu.Choice == HomeChoice.ReturnToShell) { _webBridge?.ReturnFromProgram(); return; }
            // Return focus while HOME still owns the foreground, before Windows
            // can activate the black launcher window behind it.
            if (!webApp) _resumeUntil = Environment.TickCount64 + 1200;
            RestoreTarget(target);
            if (menu.Choice != HomeChoice.RequestExit) return;
            if (webApp) HomeNative.PostMessage(target, 0x0010, 0, 0);
            else _ = RequestGameExitAsync(target, pid, generation);
        };
        menu.Closed += (_, _) =>
        {
            _home = null;
            _homeTarget = 0;
            if (_pad != null) { _pad.HomeNavigation = false; _pad.BackgroundMode = _inTray; }
        };
        menu.Show();
        watch.Start();
        menu.Activate();
        if (HomeNative.GetForegroundWindow() == target)
            ActivateShell(new WindowInteropHelper(menu).Handle, target);
    }

    private async Task RequestGameExitAsync(nint target, int pid, int generation)
    {
        // Pin this process before WM_CLOSE. Never reopen a PID after waiting, or kill a process tree.
        const uint terminate = 0x0001;
        using var handle = HomeNative.OpenProcess(terminate, false, pid);
        var posted = HomeNative.PostMessage(target, 0x0010, 0, 0);
        await Task.Delay(posted ? 6000 : 600);

        bool SameGame() => _externalInputSuspended && !_inTray && !AllowExit &&
            HomeNative.GetWindowThreadProcessId(target, out var current) != 0 && current == pid &&
            IsTrackedWindow(target);

        // Let the game display its own save/exit dialog. Never interrupt another app or HOME session.
        if (generation != _homeGeneration || _home != null || !SameGame() ||
            HomeNative.GetForegroundWindow() != target) return;

        const string denied = "Windows izin vermedi. Oyunun kendi menüsünden çıkmayı dene.";
        string name;
        try
        {
            using var game = Process.GetProcessById(pid);
            name = game.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            name = "Oyun";
        }

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ShowHome(target, pid, webApp: false, configureExit: menu =>
        {
            menu.Closed += (_, _) => closed.TrySetResult();
            if (handle.IsInvalid) { menu.ShowExitError(denied); return; }
            menu.OfferForceExit(name, () =>
            {
                if (_home != menu || _homeTarget != target || !HomeOwnsPad(menu) || !SameGame())
                    return "Oyun penceresi değişti. İşlem iptal edildi.";
                if (HomeNative.TerminateProcess(handle, 1)) return null;
                return Marshal.GetLastWin32Error() == 5 ? denied : "Oyun işlemi sonlandırılamadı.";
            });
        });
        if (_home != null) await closed.Task;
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
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint hwnd);
        [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(nint hwnd, int command);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
        [DllImport("user32.dll")] internal static extern bool PostMessage(nint hwnd, uint message, nint w, nint l);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
        [DllImport("user32.dll")] internal static extern nint MonitorFromWindow(nint hwnd, uint flags);
        [DllImport("user32.dll")] internal static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    }
}
