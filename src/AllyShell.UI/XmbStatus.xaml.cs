using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace AllyShell.UI;

public partial class XmbStatus : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    private static readonly Brush ChargingColor = new SolidColorBrush(Color.FromRgb(152, 255, 178));
    private static readonly Brush LowColor = new SolidColorBrush(Color.FromRgb(255, 151, 138));
    private static bool _twelveHour, _monthFirst;

    internal static void ApplyFormats(JsonNode? behavior)
    {
        _twelveHour = behavior?["timeFormat"]?.ToString() == "12";
        _monthFirst = behavior?["dateFormat"]?.ToString() == "MM/DD/YYYY";
    }

    public XmbStatus()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => UpdateTimer();
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => _timer.Stop();
    }

    private void UpdateTimer()
    {
        if (!IsLoaded || !IsVisible) { _timer.Stop(); return; }
        Refresh();
        _timer.Start();
    }

    private void Refresh() => RenderStatus(DateTime.Now, BatteryStatus.Read());

    internal void RenderStatus(DateTime now, BatteryStatus? battery)
    {
        DateLabel.Text = now.ToString(_monthFirst ? "M/d" : "d/M", CultureInfo.InvariantCulture);
        TimeLabel.Text = now.ToString(_twelveHour ? "h:mm tt" : "H:mm", CultureInfo.InvariantCulture);
        Hour.Angle = (now.Hour % 12 + now.Minute / 60d) * 30;
        Minute.Angle = (now.Minute + now.Second / 60d) * 6;
        Frame.Width = battery == null ? 394 : 488;
        Power.Visibility = battery == null ? Visibility.Collapsed : Visibility.Visible;
        if (battery == null) return;
        Percent.Text = $"{battery.Percent}%";
        Charge.Width = battery.Percent * .25;
        Bolt.Visibility = battery.Charging ? Visibility.Visible : Visibility.Collapsed;
        Plug.Visibility = battery.PluggedIn && !battery.Charging ? Visibility.Visible : Visibility.Collapsed;
        TextElement.SetForeground(Power, battery.Charging ? ChargingColor :
            !battery.PluggedIn && battery.Percent <= 20 ? LowColor : Foreground);
    }
}
