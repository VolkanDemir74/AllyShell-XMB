using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using AllyShell.Core.Theming;

namespace AllyShell.UI;

public sealed class XmbDisplayItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private string? _imagePath;
    private string? _backgroundPath;
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string Title { get; init; }
    public string Subtitle { get; init; } = "";
    public string Status { get; init; } = "";
    public string Glyph { get; init; } = "\uE7FC";
    public string? ImagePath { get => _imagePath; set { _imagePath=value; OnPropertyChanged(); OnPropertyChanged(nameof(HasImage)); OnPropertyChanged(nameof(ShowFallback)); } }
    public string? BackgroundPath { get => _backgroundPath; set { _backgroundPath=value; OnPropertyChanged(); } }
    public string? Action { get; init; }
    public string? InstallDirectory { get; init; }
    public bool IsGame { get; init; }
    public bool IsApplication { get; init; }
    public AllyTheme? Theme { get; init; }
    public string? SettingKey { get; init; }
    public bool WideArtwork => IsGame;
    public bool HasImage => !string.IsNullOrWhiteSpace(ImagePath) && File.Exists(ImagePath);
    public bool ShowFallback => !HasImage;
    public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class XmbDisplayCategory : INotifyPropertyChanged
{
    private bool _isSelected;
    public required string Title { get; init; }
    public required string Glyph { get; init; }
    public string? IconPath { get; init; }
    public bool HasIcon => IconPath is not null && File.Exists(IconPath);
    public bool ShowFallback => !HasIcon;
    public required List<XmbDisplayItem> Items { get; init; }
    public bool IsSelected { get => _isSelected; set { if (_isSelected == value) return; _isSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}
