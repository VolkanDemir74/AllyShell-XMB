namespace AllyShell.UI;

public sealed class XmbViewSettings
{
    public double CategoryAxisYRatio { get; init; } = 0.25;
    public double ContentAxisXRatio { get; init; } = 0.35;
    public double ContentFocusYRatio { get; init; } = 0.48;
    public double CategorySpacing { get; init; } = 160;
    public double ContentSpacing { get; init; } = 126;
    public int HorizontalDurationMs { get; init; } = 240;
    public int VerticalDurationMs { get; init; } = 180;
    public int BackgroundDelayMs { get; init; } = 500;
    public int BackgroundFadeMs { get; init; } = 450;
}
