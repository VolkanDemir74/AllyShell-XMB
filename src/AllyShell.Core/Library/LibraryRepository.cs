using AllyShell.Core.Data;
namespace AllyShell.Core.Library;

public sealed class LibraryRepository
{
    private static readonly SemaphoreSlim WriteGate = new(1, 1);
    public Task<List<LibraryEntry>> LoadAsync() => AtomicJsonStore.LoadAsync(AllyShellPaths.LibraryFile, () => new List<LibraryEntry>());
    public async Task SaveAsync(List<LibraryEntry> entries)
    {
        await WriteGate.WaitAsync();
        try { await AtomicJsonStore.SaveAsync(AllyShellPaths.LibraryFile, entries); }
        finally { WriteGate.Release(); }
    }

    // Only change placement. The frontend's projection omits process bindings,
    // original media sources and other fields needed to launch the shortcut.
    public async Task MoveMenuItemAsync(string id, string category)
    {
        if (category is not ("home" or "photo" or "music" or "video" or "tvvideo" or "network" or "game"))
            throw new InvalidDataException("Geçersiz kategori.");
        await WriteGate.WaitAsync();
        try
        {
            var entries = await ReadForImportAsync();
            var item = entries.SingleOrDefault(x => x.Id == id) ?? throw new InvalidDataException("Kısayol bulunamadı.");
            if (category == "game" && item.Kind is not (ShortcutKind.Exe or ShortcutKind.Lnk))
                throw new InvalidDataException("Oyunlar için bir program veya Windows kısayolu seç.");
            item.Category = category;
            if (ShortcutImport.Exists(entries.Where(x => x != item).ToList(), item))
                throw new InvalidDataException("Bu kısayol hedef kategoride zaten var.");
            await AtomicJsonStore.SaveAsync(AllyShellPaths.LibraryFile, entries);
        }
        finally { WriteGate.Release(); }
    }

    // Never let the normal empty-library fallback overwrite an unreadable library.
    internal async Task<List<LibraryEntry>> ReadForImportAsync()
    {
        try { return await AtomicJsonStore.ReadRequiredAsync<List<LibraryEntry>>(AllyShellPaths.LibraryFile); }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            throw new InvalidDataException("Kitaplık okunamadı. Mevcut kayıtlar korunuyor.", e);
        }
    }

    internal async Task<int> AppendAsync(IReadOnlyList<LibraryEntry> candidates)
    {
        await WriteGate.WaitAsync();
        try
        {
            var entries = await ReadForImportAsync();
            var before = entries.Count;
            foreach (var item in candidates)
                if (!ShortcutImport.Exists(entries, item)) entries.Add(item);
            if (before != entries.Count) await AtomicJsonStore.SaveAsync(AllyShellPaths.LibraryFile, entries);
            return entries.Count - before;
        }
        finally { WriteGate.Release(); }
    }
    public async Task<string> ImportArtworkAsync(string entryId, string sourcePath, string slot)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Görsel bulunamadı", sourcePath);
        var folder = Path.Combine(AllyShellPaths.CustomArtwork, entryId); Directory.CreateDirectory(folder);
        var extension = Path.GetExtension(sourcePath); var destination = Path.Combine(folder, slot.ToLowerInvariant() + extension);
        await using var input = File.OpenRead(sourcePath); await using var output = File.Create(destination); await input.CopyToAsync(output);
        return destination;
    }
}
