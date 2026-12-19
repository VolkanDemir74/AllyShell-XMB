using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace AllyShell.UI;

internal enum HomeChoice { Dismiss, Resume, RequestExit }

public partial class GameHomeWindow : Window
{
    private bool _confirming;
    private bool _right;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    internal HomeChoice Choice { get; private set; }

    public GameHomeWindow()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => UpdateStatus();
        Loaded += (_, _) => { UpdateStatus(); _clock.Start(); };
        Closed += (_, _) => _clock.Stop();
    }

    private void UpdateStatus()
    {
        var battery = BatteryStatus.Read();
        var state = battery switch
        {
            { Charging: true } => "Şarj oluyor  ",
            { PluggedIn: true } => "Prize bağlı  ",
            _ => ""
        };
        var prefix = battery is null ? "" : $"{state}%{battery.Percent}     ";
        TimeLabel.Text = prefix + DateTime.Now.ToString("HH:mm");
    }

    private void SelectRight(bool right)
    {
        _right = right;
        ReturnButton.Tag = right ? null : "selected";
        ExitButton.Tag = right ? "selected" : null;
    }

    private void ConfirmExit(bool confirm)
    {
        _confirming = confirm;
        Prompt.Text = confirm ? "Oyundan çıkılsın mı?" : "Oyuna devam edilsin mi?";
        Notice.Text = confirm ? "Kaydedilmemiş ilerlemen kaybolabilir." : "Bu menü açıkken oyun çalışmaya devam edebilir.";
        ReturnButton.Content = confirm ? "Vazgeç" : "Oyuna dön";
        ExitButton.Content = confirm ? "Evet, çık" : "Oyundan çık";
        SelectRight(false);
    }

    internal void ResumeGame()
    {
        Choice = HomeChoice.Resume;
        Close();
    }

    private void Choose(bool right)
    {
        if (right && !_confirming) { ConfirmExit(true); return; }
        if (!right && _confirming) { ConfirmExit(false); return; }
        Choice = right ? HomeChoice.RequestExit : HomeChoice.Resume;
        Close();
    }

    internal void HandleButton(string button)
    {
        switch (button)
        {
            case "DPadLeft": SelectRight(false); break;
            case "DPadRight": SelectRight(true); break;
            case "A": Choose(_right); break;
            case "B": Choose(false); break;
        }
    }

    private void ReturnClick(object sender, RoutedEventArgs e) => Choose(false);
    private void ExitClick(object sender, RoutedEventArgs e) => Choose(true);
    private void OnDeactivate(object sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() => { if (IsVisible && !IsActive) Close(); });
    }

    private void OnHomeKey(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat) return;
        switch (e.Key)
        {
            case Key.Left: SelectRight(false); break;
            case Key.Right: SelectRight(true); break;
            case Key.Enter: Choose(_right); break;
            case Key.Escape: Choose(false); break;
            default: return;
        }
        e.Handled = true;
    }
}
