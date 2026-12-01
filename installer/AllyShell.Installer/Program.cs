using System.IO.Compression;
using System.Reflection;
using System.Windows.Forms;

namespace AllyShell.Installer;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "AllyShell");
            Directory.CreateDirectory(installDir);

            using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("AllyShell-win-x64.zip")
                ?? throw new InvalidOperationException("The installer payload is missing.");
            using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
            archive.ExtractToDirectory(installDir, overwriteFiles: true);

            var executable = Path.Combine(installDir, "AllyShell.UI.exe");
            if (!File.Exists(executable)) throw new InvalidDataException("AllyShell.UI.exe was not installed.");

            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "AllyShell.lnk"), executable, installDir);
            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AllyShell.lnk"), executable, installDir);

            MessageBox.Show("AllyShell was installed successfully.", "AllyShell Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(executable) { WorkingDirectory = installDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"AllyShell installation failed.\n\n{ex.Message}", "AllyShell Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows shortcut service is unavailable.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = targetPath;
        shortcut.WorkingDirectory = workingDirectory;
        shortcut.Description = "AllyShell";
        shortcut.Save();
    }
}
