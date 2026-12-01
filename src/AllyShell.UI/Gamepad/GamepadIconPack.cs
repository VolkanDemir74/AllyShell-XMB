using System.IO;

namespace AllyShell.UI.Gamepad;

public sealed class GamepadIconPack
{
    public const double MainIconSize = 28;
    public const double ShoulderIconWidth = 38;
    public const double HintSpacing = 20;
    public string Name { get; }
    public string Root { get; }

    public GamepadIconPack(string name = "ROGAlly")
    {
        Name = name;
        Root = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "Gamepad", name);
    }

    public string? Resolve(string button)
    {
        var file = button.ToLowerInvariant() switch
        {
            "select" or "back" or "view" => "view.png",
            "start" or "menu" => "menu.png",
            "dpad" => "dpad_up_down.png",
            _ => button.ToLowerInvariant() + ".png"
        };
        var path = Path.Combine(Root, file);
        return File.Exists(path) ? path : null;
    }
}

public sealed class GamepadHint
{
    public required string Button { get; init; }
    public required string Label { get; init; }
    public string? IconPath { get; init; }
    public string? SecondaryIconPath { get; init; }
    public bool HasIcon => IconPath is not null;
    public bool UseFallback => !HasIcon;
    public bool HasSecondaryIcon => SecondaryIconPath is not null;
    public string Fallback => $"[{Button.ToUpperInvariant()}]";
    public double IconWidth => Button is "LB" or "RB" or "LT" or "RT" ? GamepadIconPack.ShoulderIconWidth : GamepadIconPack.MainIconSize;
}
