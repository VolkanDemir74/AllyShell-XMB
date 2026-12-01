using System.Text.Json;
using System.Text.Json.Serialization;

namespace AllyShell.Core.Audio;

public sealed class SoundSettings
{
    public bool Enabled { get; set; } = true;
    public double Volume { get; set; } = 0.8;
    public bool MusicEnabled { get; set; }
    public double MusicVolume { get; set; } = 0.25;
    public string? MusicFile { get; set; }
    public string ActivePackage { get; set; } = "Default";
    public Dictionary<AudioEvent, string> Mappings { get; set; } = new();

    public static SoundSettings CreateDefault() => new()
    {
        Mappings = new()
        {
            [AudioEvent.HorizontalMove] = "snd_option.wav",
            [AudioEvent.VerticalMove] = "snd_option.wav",
            [AudioEvent.Confirm] = "snd_system_ok.wav",
            [AudioEvent.Back] = "snd_cancel.wav",
            [AudioEvent.ContextOpen] = "snd_system_ok.wav",
            [AudioEvent.ContextClose] = "snd_cancel.wav",
            [AudioEvent.GameLaunch] = "gameboot_stereo.wav",
            [AudioEvent.Error] = "snd_error.wav",
            [AudioEvent.Shutdown] = "snd_system_ng.wav"
        }
    };

    public static async Task<SoundSettings> LoadAsync(string path)
    {
        try { if (File.Exists(path)) return (await JsonSerializer.DeserializeAsync<SoundSettings>(File.OpenRead(path))) ?? CreateDefault(); }
        catch { /* Corrupt settings must not prevent startup. */ }
        return CreateDefault();
    }

    public async Task SaveAsync(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } }));
        File.Move(temp, path, true);
    }

    public static async Task<SoundSettings?> LoadPackageManifestAsync(string path)
    {
        try { if(File.Exists(path)) return await JsonSerializer.DeserializeAsync<SoundSettings>(File.OpenRead(path),new JsonSerializerOptions{PropertyNameCaseInsensitive=true,Converters={new JsonStringEnumConverter()}}); } catch { }
        return null;
    }
}
