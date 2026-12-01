using System.Text.RegularExpressions;
namespace AllyShell.Core.Library;
public sealed record SteamGame(string AppId, string Name, string InstallDirectory, string? CoverPath = null, string? BackgroundPath = null);
public static class SteamGameDiscovery
{
    public static IEnumerable<SteamGame> Discover() { var roots=new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)+"\\Steam", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)+"\\Steam"}; foreach(var root in roots.Distinct()) { var vdf=Path.Combine(root,"steamapps","libraryfolders.vdf"); if(File.Exists(vdf)) foreach(var dir in ParseLibraryPaths(vdf)) foreach(var acf in Directory.EnumerateFiles(Path.Combine(dir,"steamapps"),"appmanifest_*.acf")) { var text=File.ReadAllText(acf); var id=Match(text,"appid"); var name=Match(text,"name"); var install=Match(text,"installdir"); if(id!=null && name!=null && install!=null&&!IsTool(name)) { var cache=Path.Combine(root,"appcache","librarycache"); yield return new SteamGame(id,name,Path.Combine(dir,"steamapps","common",install),FirstExisting(Path.Combine(cache,$"{id}_header.jpg"),Path.Combine(cache,$"{id}_library_600x900.jpg")),FirstExisting(Path.Combine(cache,$"{id}_library_hero.jpg"),Path.Combine(cache,$"{id}_library_hero_blur.jpg"))); } } } }
    private static bool IsTool(string name)=>name.Contains("Steamworks Common Redistributables",StringComparison.OrdinalIgnoreCase)||name.Contains("Dedicated Server",StringComparison.OrdinalIgnoreCase);
    private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);
    private static IEnumerable<string> ParseLibraryPaths(string file) { var text=File.ReadAllText(file); foreach(Match m in Regex.Matches(text,"\\\"path\\\"\\s*\\\"([^\\\"]+)\\\"",RegexOptions.IgnoreCase)) yield return m.Groups[1].Value.Replace("\\\\","\\"); }
    private static string? Match(string t,string key) => Regex.Match(t,$"\\\"{key}\\\"\\s*\\\"([^\\\"]*)\\\"",RegexOptions.IgnoreCase).Groups[1].Value is var v && !string.IsNullOrWhiteSpace(v) ? v : null;
}
