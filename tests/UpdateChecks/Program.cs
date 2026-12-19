using System.IO;
using System.IO.Compression;
using System.Text.Json;
using AllyShell.UI.Updates;

static void Check(bool success, string name)
{
    if (!success) throw new Exception(name);
    Console.WriteLine($"PASS {name}");
}

static ReleasePackage? Parse(string tag, bool preview = false, bool draft = false,
    string host = "github.com", string digest = "sha256:")
{
    var asset = new
    {
        name = "AllyShell-win-x64.zip", state = "uploaded", size = 100,
        browser_download_url = $"https://{host}/VolkanDemir74/AllyShell-XMB/releases/download/{tag}/AllyShell-win-x64.zip",
        digest = digest + new string('a', 64)
    };
    return GitHubUpdates.Parse(JsonSerializer.SerializeToElement(new
    {
        tag_name = tag, draft, prerelease = preview, assets = new[] { asset }
    }), new Version(1, 9, 0));
}

Check(Parse("v1.10.0")?.Version == new Version(1, 10, 0), "numeric comparison");
Check(Parse("v1.9.0") == null && Parse("1.8.9") == null, "no equal version or downgrade");
Check(Parse("v2.0.0", preview: true) == null && Parse("v2.0.0", draft: true) == null, "stable only");
foreach (var invalid in new Func<ReleasePackage?>[] {
    () => Parse("v2.0.0", host: "example.org"), () => Parse("v2.0.0", digest: ""), () => Parse("v2.0.0-rc")
})
{
    try { invalid(); throw new Exception("Bad release was accepted."); }
    catch (InvalidDataException) { }
}
Check(true, "reject unexpected URL, digest and tag");
var root = Directory.CreateTempSubdirectory("AllyShell-test-");
try
{
    var source = root.CreateSubdirectory("source").FullName;
    var target = root.CreateSubdirectory("target").FullName;
    var original = Path.Combine(target, "app.dll");
    var extra = Path.Combine(target, "extra.dll");
    var personal = Path.Combine(target, "unrelated.txt");
    File.WriteAllText(personal, "keep");
    File.WriteAllText(original, "old");
    File.WriteAllText(Path.Combine(source, "app.dll"), "new");
    File.WriteAllText(Path.Combine(source, "extra.dll"), "extra");
    try { UpdateInstaller.Install(source, target, () => throw new IOException("Simulated restart failure")); }
    catch (IOException) { }
    Check(File.ReadAllText(original) == "old" && !File.Exists(extra), "rollback");
    UpdateInstaller.Install(source, target, () => {});
    Check(File.ReadAllText(original) == "new" && File.Exists(extra) && File.ReadAllText(personal) == "keep", "portable install");
    var zip = Path.Combine(root.FullName, "bad.zip");
    using (var bad = ZipFile.Open(zip, ZipArchiveMode.Create)) bad.CreateEntry("../escaped.txt");
    try { GitHubUpdates.Extract(zip, Path.Combine(root.FullName, "unpack"), new Version(1, 0, 0), default); }
    catch (IOException) { }
    Check(!File.Exists(Path.Combine(root.FullName, "escaped.txt")), "ZIP traversal rejected");
    if (args is [var archive, var version])
    {
        GitHubUpdates.Extract(archive, Path.Combine(root.FullName, "release"), Version.Parse(version), default);
        Check(true, "release layout and assembly version");
    }
}
finally { root.Delete(true); }
