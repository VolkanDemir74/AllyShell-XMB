using AllyShell.Core.Data;
namespace AllyShell.Core.Theming;

public enum BackgroundEffect { Static, ClassicWave, SilkWave, Ribbon, Particles, XmbImage, CustomImage }

public sealed class BackgroundSettings
{
    public BackgroundEffect Effect { get; set; } = BackgroundEffect.Ribbon;
    public string ThemeColor { get; set; } = "#090B18";
    public string WaveColor { get; set; } = "#A8D9FF";
    public int WaveCount { get; set; } = 3;
    public double WaveThickness { get; set; } = 42;
    public double WaveOpacity { get; set; } = .20;
    public double AnimationSpeed { get; set; } = 1;
    public double WaveHeight { get; set; } = 72;
    public double SurfaceBrightness { get; set; } = 1;
    public double EdgeSoftness { get; set; } = .65;
    public double PerspectiveDepth { get; set; } = 1;
    public bool ShowParticles { get; set; } = true;
    public int ParticleDensity { get; set; } = 28;
    public double ParticleBrightness { get; set; } = 1;
    public bool UseThemeColor { get; set; } = true;
    public bool ShowDynamicGameBackgrounds { get; set; } = true;
    public int FpsLimit { get; set; } = 30;
    public string? CustomImagePath { get; set; }
}

public static class BackgroundSettingsStore
{
    public static string Path => System.IO.Path.Combine(AllyShellPaths.Themes, "background.json");
    public static Task<BackgroundSettings> LoadAsync() => AtomicJsonStore.LoadAsync(Path, () => new BackgroundSettings());
    public static Task SaveAsync(BackgroundSettings value) => AtomicJsonStore.SaveAsync(Path, value);
}
