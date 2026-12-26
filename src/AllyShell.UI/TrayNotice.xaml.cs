using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace AllyShell.UI;

internal partial class TrayNotice : Window
{
    internal TrayNotice(System.Drawing.Icon icon, bool guideEnabled, Action open)
    {
        InitializeComponent();
        Logo.Source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
            System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        Hint.Text = guideEnabled
            ? "Açmak için tıklayın veya PS ya da Xbox düğmesine basın."
            : "AllyShell’i açmak için tıklayın.";
        var area = SystemParameters.WorkArea;
        Left = Math.Max(area.Left, area.Right - Width - 12);
        Top = Math.Max(area.Top, area.Bottom - Height - 12);
        // LANtern creates its borderless notice after startup, while the tray
        // process itself may stay alive all day. Watch only while our notice is up.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) => PositionNotice();
        SourceInitialized += (_, _) => { PositionNotice(); timer.Start(); };
        Closed += (_, _) => timer.Stop();
        MouseLeftButtonUp += (_, _) => open();
        MouseRightButtonUp += (_, _) => Close();
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(350))
            { BeginTime = TimeSpan.FromSeconds(6) };
        fade.Completed += (_, _) => { if (IsVisible) Close(); };
        BeginAnimation(OpacityProperty, fade);
    }

    private void PositionNotice()
    {
        var area = SystemParameters.WorkArea;
        var bottom = area.Bottom - 12;
        var dpi = VisualTreeHelper.GetDpi(this);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var r) ||
                r.Right <= Left * dpi.DpiScaleX || r.Left >= (Left + Width) * dpi.DpiScaleX ||
                r.Top >= bottom * dpi.DpiScaleY || r.Bottom <= (bottom - Height) * dpi.DpiScaleY ||
                r.Right <= r.Left || r.Bottom <= r.Top ||
                r.Right - r.Left > 500 * dpi.DpiScaleX || r.Bottom - r.Top > 160 * dpi.DpiScaleY ||
                GetWindowTextLength(hwnd) != 0) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == Environment.ProcessId || pid <= 0) return true;
            try
            {
                using var process = Process.GetProcessById(pid);
                if (!process.ProcessName.Equals("LANtern", StringComparison.OrdinalIgnoreCase)) return true;
                bottom = r.Top / dpi.DpiScaleY - 10;
                return false;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return true; // The window can disappear during enumeration.
            }
        }, 0);
        Top = Math.Max(area.Top, bottom - Height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectPixels { public int Left, Top, Right, Bottom; }
    private delegate bool WindowCallback(nint hwnd, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RectPixels rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
}
