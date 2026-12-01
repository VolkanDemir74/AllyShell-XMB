using System.Windows.Controls;

namespace AllyShell.UI.Gamepad;

public partial class GamepadHintBar : UserControl
{
    private readonly GamepadIconPack _pack = new();
    public GamepadHintBar() => InitializeComponent();

    public void SetHints(params (string Button, string Label)[] hints) => HintItems.ItemsSource = hints
        .Select(hint => new GamepadHint
        {
            Button = hint.Button,
            Label = hint.Label,
            IconPath = _pack.Resolve(hint.Button == "LB+RB" ? "LB" : hint.Button),
            SecondaryIconPath = hint.Button == "LB+RB" ? _pack.Resolve("RB") : null
        })
        .ToArray();
}
