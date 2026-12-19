using System.Windows;
using System.Windows.Input;

namespace AllyShell.UI;

internal enum HomeChoice { Dismiss, Resume, RequestExit }

public partial class GameHomeWindow : Window
{
    private bool _confirming;
    internal HomeChoice Choice { get; private set; }

    public GameHomeWindow()
    {
        InitializeComponent();
        Choices.Chosen += Choose;
        ConfirmExit(false);
    }

    private void ConfirmExit(bool confirm)
    {
        _confirming = confirm;
        if (confirm)
            Choices.SetChoices("Oyundan çıkılsın mı?", "Kaydedilmemiş ilerlemen kaybolabilir.", "Vazgeç", "Evet, çık");
        else
            Choices.SetChoices("Oyuna devam edilsin mi?", "Bu menü açıkken oyun çalışmaya devam edebilir.", "Oyuna dön", "Oyundan çık");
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

    internal void HandleButton(string button) => Choices.HandleButton(button);
    private void OnHomeKey(object sender, KeyEventArgs e) => Choices.HandleKey(e);
    private void OnDeactivate(object sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() => { if (IsVisible && !IsActive) Close(); });
    }
}
