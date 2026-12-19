using System.Windows;
using System.Windows.Input;

namespace AllyShell.UI;

internal enum HomeChoice { Dismiss, Resume, RequestExit, ReturnToShell }

public partial class GameHomeWindow : Window
{
    private bool _confirming;
    private readonly bool _webApp;
    internal HomeChoice Choice { get; private set; }

    public GameHomeWindow(bool webApp = false)
    {
        _webApp = webApp;
        InitializeComponent();
        Choices.Chosen += Choose;
        ConfirmExit(false);
    }

    private void ConfirmExit(bool confirm)
    {
        _confirming = confirm;
        if (_webApp && confirm)
            Choices.SetChoices("Uygulama kapatılsın mı?", "Yalnızca bu tarayıcı penceresi kapanacak.", "Vazgeç", "Evet, kapat");
        else if (_webApp)
            Choices.SetChoices("Uygulama açık.", "Geri tuşuyla uygulamaya dönebilirsin.", "XMB’ye dön", "Uygulamayı kapat");
        else if (confirm)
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
        Choice = right ? HomeChoice.RequestExit : _webApp ? HomeChoice.ReturnToShell : HomeChoice.Resume;
        Close();
    }

    internal void HandleButton(string button)
    {
        if (_webApp && !_confirming && button == "B") ResumeGame();
        else Choices.HandleButton(button);
    }
    private void OnHomeKey(object sender, KeyEventArgs e)
    {
        if (_webApp && !_confirming && e.Key == Key.Escape)
        {
            e.Handled = true;
            if (!e.IsRepeat) ResumeGame();
        }
        else Choices.HandleKey(e);
    }
    private void OnDeactivate(object sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() => { if (IsVisible && !IsActive) Close(); });
    }
}
