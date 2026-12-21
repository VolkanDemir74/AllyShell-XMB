using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AllyShell.Core.Data;

namespace AllyShell.Core.Library;

internal static class GameFileShortcut
{
    internal static LibraryEntry Read(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path).Trim();
        if (name.Length == 0 || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new InvalidDataException();

        var item = new LibraryEntry { Name = name, Category = "game", Platform = "PC", Source = "Manual" };
        var extension = Path.GetExtension(path).ToLowerInvariant();
        switch (extension)
        {
            case ".exe":
                item.Kind = ShortcutKind.Exe;
                item.Target = Path.GetFullPath(path);
                item.WorkingDirectory = Path.GetDirectoryName(item.Target);
                return item;
            case ".lnk":
                if (ResolveWindowsLink(path, item)) return item;
                break;
            case ".url":
                if (ResolveInternetLink(path, item)) return item;
                break;
            default:
                throw new InvalidDataException();
        }

        // Use the contents for identity so different shortcuts with the same name coexist.
        var folder = Path.Combine(AllyShellPaths.Root, "Shortcuts");
        Directory.CreateDirectory(folder);
        using var source = File.OpenRead(path);
        var hash = SHA256.HashData(source);
        var copy = Path.Combine(folder, Convert.ToHexString(hash) + extension);
        if (!File.Exists(copy)) File.Copy(path, copy);
        using var saved = File.OpenRead(copy);
        if (!SHA256.HashData(saved).SequenceEqual(hash)) throw new InvalidDataException();
        item.Target = copy;
        item.Kind = ShortcutKind.Lnk;
        return item;
    }

    private static bool ResolveWindowsLink(string path, LibraryEntry item)
    {
        object? shell = null, shortcut = null;
        try
        {
            // CreateShortcut opens an existing link for reading. Never call Save or Run.
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null || (shell = Activator.CreateInstance(type)) == null) return false;
            shortcut = ((dynamic)shell).CreateShortcut(path);
            dynamic link = shortcut;
            string target = Environment.ExpandEnvironmentVariables((string)link.TargetPath).Trim().Trim('"');
            if (!Path.IsPathFullyQualified(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(target)) return false;
            string arguments = link.Arguments;
            string working = Environment.ExpandEnvironmentVariables((string)link.WorkingDirectory).Trim().Trim('"');
            if (working.Length > 0 && (!Path.IsPathFullyQualified(working) || !Directory.Exists(working))) return false;
            item.Kind = ShortcutKind.Exe;
            item.Target = Path.GetFullPath(target);
            item.Arguments = string.IsNullOrWhiteSpace(arguments) ? null : arguments;
            item.WorkingDirectory = working.Length == 0 ? Path.GetDirectoryName(item.Target) : working;
            return true;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or ArgumentException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or NotSupportedException or IOException)
        {
            return false;
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.ReleaseComObject(shortcut);
            if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
    }

    private static bool ResolveInternetLink(string path, LibraryEntry item)
    {
        if (new FileInfo(path).Length > 65536) return false;
        var inSection = false;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) inSection = line.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase);
            if (!inSection || !line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) continue;
            var url = line[4..].Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.IsFile || url.Contains('\uFFFD')) return false;
            item.Target = url;
            item.Kind = ShortcutKind.Uri;
            item.Source = "InternetShortcut";
            return true;
        }
        return false;
    }
}
