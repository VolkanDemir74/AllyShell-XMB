using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AllyShell.UI;

// Native counterpart of the WebView confirmation. The owner decides what each choice does.
public partial class XmbConfirmation : UserControl
{
    private bool _right;
    public event Action<bool>? Chosen;

    public XmbConfirmation() => InitializeComponent();

    public void SetChoices(string prompt, string notice, string left, string right, bool selectRight = false)
    {
        Prompt.Text = prompt;
        Notice.Text = notice;
        LeftChoice.Content = left;
        RightChoice.Content = right;
        SelectRight(selectRight);
    }

    private void SelectRight(bool right)
    {
        _right = right;
        LeftChoice.Tag = right ? null : "selected";
        RightChoice.Tag = right ? "selected" : null;
    }

    private void OnChoicePointer(object sender, MouseEventArgs e) => SelectRight(sender == RightChoice);
    private void OnClick(object sender, RoutedEventArgs e) => Chosen?.Invoke(sender == RightChoice);

    public void HandleButton(string button)
    {
        switch (button)
        {
            case "DPadLeft": SelectRight(false); break;
            case "DPadRight": SelectRight(true); break;
            case "A": Chosen?.Invoke(_right); break;
            case "B": Chosen?.Invoke(false); break;
        }
    }

    public void HandleKey(KeyEventArgs e)
    {
        if (e.IsRepeat) return;
        var button = e.Key switch
        {
            Key.Left => "DPadLeft", Key.Right => "DPadRight",
            Key.Enter => "A", Key.Escape => "B", _ => null
        };
        if (button == null) return;
        HandleButton(button);
        e.Handled = true;
    }
}
