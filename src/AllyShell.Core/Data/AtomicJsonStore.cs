using System.Text.Json;
using System.Text.Json.Serialization;
namespace AllyShell.Core.Data;

public static class AtomicJsonStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
    internal static async Task<T> ReadRequiredAsync<T>(string path) =>
        JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(path), Options)
            ?? throw new InvalidDataException("Kayıt dosyası boş.");
    public static async Task<T> LoadAsync<T>(string path, Func<T> fallback)
    {
        try { if (File.Exists(path)) return JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(path), Options) ?? fallback(); } catch { }
        return fallback();
    }
    public static async Task SaveAsync<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(value, Options)); File.Move(temp, path, true);
    }
}
