using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace AllyShell.UI.Web;

// Keep the shell in Alt+Tab while the external window has focus. A browser
// process may live on after the last app window closes, or exit at handoff.
internal sealed class ProgramReturn : IDisposable
{
    private readonly Window _shell;
    private readonly TaskCompletionSource _returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _left;
    internal bool LeftShell => _left;
    private readonly string? _browser;
    private readonly HashSet<nint> _existing = [];
    private nint _browserWindow;
    private int _browserPid;
    internal bool IsWebApp => _browser != null;
    internal bool OwnsWindow(nint hwnd, int pid) =>
        hwnd != 0 && hwnd == _browserWindow && pid == _browserPid && !_returned.Task.IsCompleted;

    internal ProgramReturn(Window shell, string? browser = null)
    {
        _shell = shell;
        _browser = browser;
        if (IsWebApp) EnumWindows((hwnd, _) => { _existing.Add(hwnd); return true; }, 0);
        _left = !shell.IsActive;
        shell.Deactivated += Left;
        shell.Activated += Activated;
        shell.Closed += Closed;
    }

    private void Left(object? sender, EventArgs args) => _left = true;
    private void Activated(object? sender, EventArgs args)
    {
        if (_left) Return();
    }
    private void Closed(object? sender, EventArgs args) => Return();
    internal void Return() => _returned.TrySetResult();

    internal async Task WaitAsync()
    {
        // A broken shortcut or blocked launch might never take focus.
        if (IsWebApp)
        {
            var started = Environment.TickCount64;
            while (!_returned.Task.IsCompleted && Environment.TickCount64 - started < 5000)
            {
                if (_left && CaptureBrowserWindow()) break;
                await Task.WhenAny(_returned.Task, Task.Delay(100));
            }
        }
        else await Task.WhenAny(_returned.Task, Task.Delay(5000));
        if (!_left && _shell.IsActive) Return();
        await _returned.Task;
    }

    // Chromium can hand off to an existing process. Pin one newly opened
    // window during launch, never whichever tab happens to be active later.
    private bool CaptureBrowserWindow()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0 || _existing.Contains(hwnd) || GetWindowThreadProcessId(hwnd, out var pid) == 0) return false;
        var name = new StringBuilder(64);
        if (GetClassName(hwnd, name, name.Capacity) == 0 || name.ToString() != "Chrome_WidgetWin_1") return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!string.Equals(process.MainModule?.FileName, _browser, StringComparison.OrdinalIgnoreCase)) return false;
            _browserWindow = hwnd;
            _browserPid = pid;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private delegate bool WindowCallback(nint hwnd, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int size);

    public void Dispose()
    {
        _shell.Deactivated -= Left;
        _shell.Activated -= Activated;
        _shell.Closed -= Closed;
    }
}
