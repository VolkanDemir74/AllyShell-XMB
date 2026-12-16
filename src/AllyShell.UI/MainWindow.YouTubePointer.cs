using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;

namespace AllyShell.UI;

public partial class MainWindow
{
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);

    private bool _pointerListening;
    private SonyTouchpad? _touchpad;
    private long _lastStickTick, _lastPointerTick;

    private void EnableYouTubePointer()
    {
        if (_pointerListening || _pad is null || _youtubeSearching || _youtube?.CoreWebView2 is null) return;
        _pointerListening = true;
        _pad.RightStickMoved += OnYouTubeStick;
        _touchpad = SonyTouchpad.Listen(this, _pad.SelectedControllerId, MoveYouTubePointer);
    }

    private void DisableYouTubePointer()
    {
        _pointerListening = false;
        if (_pad is not null) _pad.RightStickMoved -= OnYouTubeStick;
        _touchpad?.Dispose();
        _touchpad = null;
        _lastStickTick = _lastPointerTick = 0;
    }

    private void OnYouTubeStick(double x, double y) => Dispatcher.Invoke(() =>
    {
        var now = Environment.TickCount64;
        var ms = now - _lastStickTick;
        _lastStickTick = now;
        var magnitude = Math.Sqrt(x * x + y * y);
        var deflection = (Math.Min(1, magnitude) - 0.2) / 0.8;
        var distance = Math.Max(1, deflection * deflection * 1.65 * (ms is > 0 and <= 40 ? ms : 16));
        MoveYouTubePointer(distance * x / magnitude, distance * y / magnitude);
    });

    private static bool TryGetYouTubePoint(WebView2 view, out Point point)
    {
        point = default;
        if (!view.IsVisible || !GetCursorPos(out var screen)) return false;
        point = view.PointFromScreen(new Point(screen.X, screen.Y));
        return point.X >= 0 && point.Y >= 0 && point.X < view.ActualWidth && point.Y < view.ActualHeight;
    }

    private void MoveYouTubePointer(double dx, double dy)
    {
        if (!_pointerListening || !IsActive || _externalInputSuspended || _youtubeSearching ||
            _youtube is not { IsVisible: true, ActualWidth: > 1, ActualHeight: > 1 } view) return;
        if (!TryGetYouTubePoint(view, out var p)) p = new Point(view.ActualWidth / 2, view.ActualHeight / 2);
        var screen = view.PointToScreen(new Point(Math.Clamp(p.X + dx, 0, view.ActualWidth - 1),
                                                  Math.Clamp(p.Y + dy, 0, view.ActualHeight - 1)));
        if (!SetCursorPos((int)Math.Round(screen.X), (int)Math.Round(screen.Y))) return;
        // Entering from outside the view can produce a mousemove with zero movement.
        var now = Environment.TickCount64;
        if (_lastPointerTick == 0 || now - _lastPointerTick > 200)
            _ = SendYouTubeActionAsync(view, "pointer");
        _lastPointerTick = now;
    }

    // Deliver clicks to this browser only, never to another window via system-wide mouse input.
    private async Task ClickYouTubeAsync(WebView2 view, Point point, bool right)
    {
        try
        {
            var core = view.CoreWebView2;
            var x = point.X / view.ZoomFactor;
            var y = point.Y / view.ZoomFactor;
            Task Send(string type, int buttons) => core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                JsonSerializer.Serialize(new { type, x, y, button = right ? "right" : "left", buttons, clickCount = 1 }));
            await Send("mousePressed", right ? 2 : 1);
            if (_youtube == view) await Send("mouseReleased", 0);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ArgumentException)
        {
            Debug.WriteLine(ex);
        }
    }
}
