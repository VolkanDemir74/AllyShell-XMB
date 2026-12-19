using System.Text.Json;
using AllyShell.Core.Data;
using AllyShell.Core.Library;

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine($"PASS {message}");
}

static async Task Reject(Func<Task> action)
{
    try { await action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Invalid request was accepted");
}

var dir = Directory.CreateTempSubdirectory("AllyShell-ShortcutChecks-");
Environment.SetEnvironmentVariable("ALLYSHELL_DATA_ROOT", dir.FullName);
try
{
    var repo = new LibraryRepository();
    var importer = new ShortcutImport(repo);
    const string web = """{"name":"Video","target":"https://EXAMPLE.org","description":"Örnek"}""";
    const string display = """{"name":"Ekran","target":"ms-settings:display","category":"home"}""";
    var preview = await importer.PreviewAsync("```json\n" + web + "\n```");
    Check(preview.Rows is [{ Duplicate:false, Category:"network", Kind:ShortcutKind.WebUrl }] &&
          !File.Exists(AllyShellPaths.LibraryFile), "Markdown preview leaves disk untouched");
    await Reject(() => importer.ConfirmAsync(Guid.NewGuid()));
    Check(await importer.ConfirmAsync(preview.Token) == 1, "single confirmation");
    await Reject(() => importer.ConfirmAsync(preview.Token));

    var entries = await repo.LoadAsync();
    var id = entries.Single().Id;
    entries[0].Artwork.Icon.Path = "original";
    entries[0].IsFavorite = true;
    await repo.SaveAsync(entries);
    preview = await importer.PreviewAsync("{\"shortcuts\":[" + web + "," + display + "," + display + "]}");
    Check(preview.Rows.Select(r => r.Duplicate).SequenceEqual([true, false, true]), "existing and in-batch repeats");
    Check(await importer.ConfirmAsync(preview.Token) == 1, "only new rows appended");
    entries = await repo.LoadAsync();
    Check(entries.Count == 2 && entries[0].Id == id && entries[0].Artwork.Icon.Path == "original" &&
          entries[0].IsFavorite && entries[1].Kind == ShortcutKind.Uri, "preserves existing metadata");
    var link = Path.Combine(dir.FullName, "Netflix.lnk");
    await File.WriteAllTextAsync(link, "");
    var local = await importer.PreviewAsync(JsonSerializer.Serialize(new { name="Netflix", target=link.Replace('\\','/'), category="tvvideo" }));
    Check(local.Rows.Single().Kind == ShortcutKind.Lnk, "Windows shortcut");
    var exe = await importer.PreviewAsync("""{"name":"Test","target":"%SystemRoot%/System32/notepad.exe","category":"game"}""");
    Check(exe.Rows.Single().Kind == ShortcutKind.Exe, "local EXE and known folder");
    await Reject(() => importer.ConfirmAsync(local.Token));
    var before = await File.ReadAllTextAsync(AllyShellPaths.LibraryFile);
    foreach (var bad in new[]
    {
        "", "{}", "[", "[]", "[" + web + ",{}]", new string('x', 65537),
        "[" + string.Join(",", Enumerable.Repeat(display, 51)) + "]",
        """{"name":"x","target":"javascript:alert(1)"}""",
        """{"name":"x","target":"https://example.org","arguments":"/c calc"}""",
        """{"name":"x","target":"%SystemRoot%/System32/notepad.exe","arguments":["-a",22]}""",
        """{"name":"x","target":"%SystemRoot%/System32/notepad.exe","args":"a","arguments":"b"}""",
        """{"name":"x","target":"ms-settings:","music":"https://notyoutube.com/watch?v=abcdefghijk"}""",
        """{"name":"x","target":"ms-settings:","video":"https://youtube.com/shorts/too-short"}""",
        """{"name":"x","target":"ms-settings:","artwork":{"icon":"https://steamdb.info/app/123"}}""",
        """{"name":"x","target":"ms-settings:","cover":"https://127.0.0.1/a.jpg"}""",
        """{"name":"x","target":"ms-settings:","artwork":{"target":"ms-settings:display"}}""",
        """{"name":"x","target":"ms-settings:","background":"file:///C:/a.png"}""",
        """{"name":"x","target":"ms-settings:","id":"overwrite"}""",
        """{"name":"x","name":"again","target":"ms-settings:"}""",
        """{"name":"x","target":"https://example.org","kind":"Exe"}""",
        """{"name":"x","target":"//server/share/a.lnk"}""",
        """{"name":"x","target":"%SECRET%/foo.exe"}""",
        """{"name":"x","target":"steam://run/123","category":"game"}""",
        """{"name":"x","target":"https://example.org","category":"missing"}"""
    }) await Reject(() => importer.PreviewAsync(bad));
    Check(await File.ReadAllTextAsync(AllyShellPaths.LibraryFile) == before, "invalid imports never write partial data");
    preview = await importer.PreviewAsync("[" + web + "," + display + "]");
    Check(await importer.ConfirmAsync(preview.Token) == 0, "idempotent repeated import");
    var second = new ShortcutImport(repo);
    const string next = """{"name":"Music","target":"spotify:","category":"music"}""";
    var a = await importer.PreviewAsync(next);
    var b = await second.PreviewAsync(next);
    var results = await Task.WhenAll(importer.ConfirmAsync(a.Token), second.ConfirmAsync(b.Token));
    Check(results.Sum() == 1 && (await repo.LoadAsync()).Count == 3, "rechecks duplicates at write time");
    const string variants = """
        [
          {"name":"Plain","target":"%SystemRoot%/System32/notepad.exe"},
          {"name":"Mode","target":"%SystemRoot%/System32/notepad.exe","arguments":"-mode \"two words\""},
          {"name":"Alias","target":"%SystemRoot%/System32/notepad.exe","args":["-mode","two words"]},
          {"name":"Other","target":"%SystemRoot%/System32/notepad.exe","arguments":["-Mode","a b\\","","x\"y"],
           "artwork":{"icon":"https://example.org/icon.webp","cover":"https://example.org/a.jpg?size=2",
                      "background":"https://example.org/bg.png","logo":"https://example.org/logo.png"},
           "music":"https://music.youtube.com/watch?v=abcdefghijk&list=123","previewVideo":"https://youtube.com/shorts/ABCDEFGHIJK?feature=share"}
        ]
        """;
    preview = await importer.PreviewAsync(variants);
    Check(preview.Rows.Select(r => r.Duplicate).SequenceEqual([false,false,true,false]) &&
        preview.Rows[3].Media.Count == 6, "distinct arguments, equivalent string/array, media preview");
    Check(await importer.ConfirmAsync(preview.Token) == 3, "variants saved in one batch");
    var other = (await repo.LoadAsync()).Single(x => x.Name == "Other");
    Check(other.Arguments == "-Mode \"a b\\\\\" \"\" \"x\\\"y\"" && other.MusicMediaId == "abcdefghijk" &&
        other.MusicProvider == "yt-dlp" && other.Artwork.Hero.IsManual &&
        ShortcutMedia.YouTubeId(other.Artwork.PreviewVideo.Path) == "ABCDEFGHIJK", "Windows quoting and YouTube assignments round-trip");
    Check((await importer.PreviewAsync(variants)).Rows.All(x => x.Duplicate), "all variants idempotent");
    var media = await importer.PreviewAsync("""
        {"name":"Direct","target":"ms-settings:network","preview":"https://example.org/clip.mp4",
         "music":"https://example.org/music.mp3","cover":"https://example.org/cover.jpg"}
        """);
    await importer.ConfirmAsync(media.Token);
    var direct = (await repo.LoadAsync()).Single(x => x.Name=="Direct");
    Check(direct.MusicSourceType == MusicSourceType.OnlineAudioStream &&
        direct.Artwork.PreviewVideo.Path == "https://example.org/clip.mp4" &&
        direct.Artwork.Cover.IsManual && ShortcutMedia.YouTubeId("https://youtu.be/ABCDEFGHIJK?t=3") == "ABCDEFGHIJK",
        "direct media, cover and YouTube short URL");
    var moved = other.Category == "music" ? "home" : "music";
    await repo.MoveMenuItemAsync(other.Id, moved);
    other.Category = moved;
    Check(JsonSerializer.Serialize((await repo.LoadAsync()).Single(x => x.Id == other.Id)) == JsonSerializer.Serialize(other),
        "triangle move changes only category, preserving arguments and media");
    await Reject(() => repo.MoveMenuItemAsync(direct.Id, "game"));
    await Reject(() => repo.MoveMenuItemAsync(direct.Id, "settings"));
    Check((await repo.LoadAsync()).Single(x => x.Id == direct.Id).Category == direct.Category,
        "unsupported category leaves original intact");
    preview = await importer.PreviewAsync(web);
    await File.WriteAllTextAsync(AllyShellPaths.LibraryFile, "{");
    await Reject(() => importer.ConfirmAsync(preview.Token));
    await Reject(() => importer.PreviewAsync(web));
    Check(await File.ReadAllTextAsync(AllyShellPaths.LibraryFile) == "{", "unreadable library stays intact");
}
finally { dir.Delete(recursive: true); }
