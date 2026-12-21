using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace AllyShell.Installer;

internal static class Program
{
    private const string Exe = "AllyShell.UI.exe";
    private static readonly string Version = typeof(Program).Assembly.GetName().Version!.ToString(3);
    private static readonly string InstallDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "AllyShell");

    [STAThread]
    private static int Main(string[] args)
    {
        // Exercise the bundled EXE and its actual payload without installing on the build machine.
        if (args is ["--verify", var digest])
        {
            var sandbox = Directory.CreateTempSubdirectory("AllyShell-setup-test-");
            try
            {
                using var payload = OpenPayload();
                if (!Convert.ToHexString(SHA256.HashData(payload)).Equals(digest, StringComparison.OrdinalIgnoreCase)) return 2;
                var target = Path.Combine(sandbox.FullName, "app");
                Install(target, null);
                File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");
                Install(target, null);
                return File.ReadAllText(Path.Combine(target, "keep.txt")) == "keep" ? 0 : 3;
            }
            catch { return 1; }
            finally { sandbox.Delete(true); }
        }
        if (args.Length != 0) return 1;

        ApplicationConfiguration.Initialize();
        using var setup = new Mutex(true, @"Local\AllyShell.Setup", out var first);
        if (!first) return 1;
        using var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        using var window = new Form
        {
            Icon = icon,
            Text = "AllyShell Kurulumu", StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(560, 248), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, AutoScaleMode = AutoScaleMode.Dpi,
            BackColor = Color.FromArgb(18, 32, 51), ForeColor = Color.White,
            Font = new Font("Segoe UI", 10)
        };
        var title = new Label { Text = $"AllyShell   v{Version}", AutoSize = true, Location = new(26, 20), Font = new Font("Segoe UI", 19) };
        var status = new Label { Text = "Bu bilgisayardaki kullanıcı hesabınıza kurulacak.", AutoSize = false, Bounds = new(28, 78, 505, 28) };
        var path = new Label { Text = InstallDir, AutoEllipsis = true, Bounds = new(28, 106, 505, 26), ForeColor = Color.LightSteelBlue };
        var bar = new ProgressBar { Bounds = new(30, 148, 500, 9), Maximum = 100 };
        var next = new Button { Text = "Kur", Bounds = new(408, 186, 122, 36), BackColor = Color.White, ForeColor = window.BackColor, FlatStyle = FlatStyle.Flat };
        var cancel = new Button { Text = "İptal", Bounds = new(276, 186, 118, 36), FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.Cancel };
        window.Controls.AddRange([title, status, path, bar, next, cancel]);
        window.AcceptButton = next;
        window.CancelButton = cancel;
        bool busy = false, installed = false;
        window.FormClosing += (_, e) => e.Cancel = busy;
        next.Click += async (_, _) =>
        {
            if (busy) return;
            if (installed)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(Path.Combine(InstallDir, Exe)) { WorkingDirectory = InstallDir, UseShellExecute = true });
                    window.Close();
                }
                catch (Exception ex) { MessageBox.Show(window, ex.Message, window.Text); }
                return;
            }
            if (EventWaitHandle.TryOpenExisting(@"Local\AllyShell.ShowWindow", out var running))
            {
                running.Dispose();
                MessageBox.Show(window, "Önce sistem tepsisindeki AllyShell simgesinden “Tamamen çık”ı seçin. Ardından kurulumu tekrar başlatın.", window.Text);
                return;
            }
            busy = true;
            next.Enabled = cancel.Enabled = false;
            status.Text = "AllyShell kuruluyor…";
            var progress = new Progress<int>(value => bar.Value = value);
            try
            {
                await Task.Run(() => Install(InstallDir, progress));
                installed = true;
                status.Text = "Kurulum tamamlandı.";
                next.Text = "Başlat";
                cancel.Text = "Kapat";
                bar.Value = 100;
                var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                foreach (var folder in new[] { programs, desktop })
                {
                    if (string.IsNullOrEmpty(folder)) continue;
                    try { CreateShortcut(folder); }
                    catch { status.Text = "Kurulum tamamlandı. Bazı kısayollar oluşturulamadı."; }
                }
            }
            catch (Exception ex)
            {
                status.Text = "Kurulum tamamlanamadı.";
                MessageBox.Show(window, ex.Message, window.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                busy = false;
                next.Enabled = cancel.Enabled = true;
                next.Focus();
            }
        };
        Application.Run(window);
        return 0;
    }

    private static Stream OpenPayload() => typeof(Program).Assembly.GetManifestResourceStream("AllyShell-win-x64.zip")
        ?? throw new InvalidDataException("Kurulum paketi bulunamadı.");

    private static void Install(string target, IProgress<int>? progress)
    {
        using var payload = OpenPayload();
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var work = parent.CreateSubdirectory($".allyshell-setup-{Guid.NewGuid():N}");
        var source = Path.Combine(work.FullName, "new");
        var backup = Path.Combine(work.FullName, "old");
        var changes = new Stack<(string Destination, string? Original)>();
        var cleanup = true;
        try
        {
            archive.ExtractToDirectory(source);
            if (!File.Exists(Path.Combine(source, Exe)) || !File.Exists(Path.Combine(source, "coreclr.dll")) ||
                !File.Exists(Path.Combine(source, "Assets", "Frontend", "MaXMB", "index.html")) ||
                AssemblyName.GetAssemblyName(Path.Combine(source, "AllyShell.UI.dll")).Version?.ToString(3) != Version)
                throw new InvalidDataException("Kurulum paketinin içeriği veya sürümü hatalı.");
            progress?.Report(50);
            var files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
            var last = 50;
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(source, file);
                var folder = target;
                foreach (var part in relative.Split(Path.DirectorySeparatorChar).SkipLast(1).Prepend(""))
                {
                    folder = Path.Combine(folder, part);
                    if (Directory.CreateDirectory(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Bağlantılı bir klasöre kurulum yapılamaz.");
                }
                var destination = Path.Combine(target, relative);
                string? original = null;
                if (File.Exists(destination))
                {
                    original = Path.Combine(backup, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    File.Move(destination, original);
                }
                changes.Push((destination, original));
                File.Move(file, destination);
                var value = 50 + changes.Count * 50 / files.Length;
                if (value != last) progress?.Report(last = value);
            }
        }
        catch
        {
            cleanup = false;
            foreach (var (destination, original) in changes)
            {
                if (original == null) File.Delete(destination);
                else File.Move(original, destination, overwrite: true);
            }
            cleanup = true;
            throw;
        }
        finally
        {
            if (cleanup)
            {
                try { work.Delete(true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
            }
        }
    }

    private static void CreateShortcut(string folder)
    {
        Directory.CreateDirectory(folder);
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException();
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic shortcut = shell.CreateShortcut(Path.Combine(folder, "AllyShell.lnk"));
        shortcut.TargetPath = Path.Combine(InstallDir, Exe);
        shortcut.WorkingDirectory = InstallDir;
        shortcut.Description = "AllyShell";
        shortcut.Save();
    }
}
