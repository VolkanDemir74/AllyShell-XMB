using AllyShell.Core.Data;
namespace AllyShell.Core.Library;

public sealed class LibraryRepository
{
    public Task<List<LibraryEntry>> LoadAsync() => AtomicJsonStore.LoadAsync(AllyShellPaths.LibraryFile, () => new List<LibraryEntry>());
    public Task SaveAsync(List<LibraryEntry> entries) => AtomicJsonStore.SaveAsync(AllyShellPaths.LibraryFile, entries);
    public async Task<string> ImportArtworkAsync(string entryId, string sourcePath, string slot)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Görsel bulunamadı", sourcePath);
        var folder = Path.Combine(AllyShellPaths.CustomArtwork, entryId); Directory.CreateDirectory(folder);
        var extension = Path.GetExtension(sourcePath); var destination = Path.Combine(folder, slot.ToLowerInvariant() + extension);
        await using var input = File.OpenRead(sourcePath); await using var output = File.Create(destination); await input.CopyToAsync(output);
        return destination;
    }
}
