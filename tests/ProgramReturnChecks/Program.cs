using System.Reflection;
using System.IO;
using System.Windows;
using AllyShell.Core.Data;
using AllyShell.Core.Launching;
using AllyShell.Core.Library;
using AllyShell.Core.Platform;
using AllyShell.UI.Web;

internal sealed class TestWindow : Window
{
    internal void Leave() => OnDeactivated(EventArgs.Empty);
    internal void Reactivate() => OnActivated(EventArgs.Empty);
}

internal static class Program
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine($"PASS {message}");
    }

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--game-probe", var marker])
        {
            File.AppendAllText(marker, Environment.ProcessId + Environment.NewLine);
            for (int n = 0; n < 100 && !File.Exists(marker + ".done"); n++) Thread.Sleep(100);
            return;
        }
        var link = new LibraryEntry { Target = @"C:\Apps\Netflix.lnk", Category = "game", Kind = ShortcutKind.Lnk };
        Check(link.UsesShellActivation(), "Windows app shortcut in Games");
        link.Kind = ShortcutKind.Exe;
        Check(link.UsesShellActivation(), "shortcut with legacy EXE type");
        link.Target = "explorer.exe";
        link.Arguments = @"shell:AppsFolder\Example!App";
        Check(link.UsesShellActivation(), "packaged application via Explorer");
        link.ProcessName = "game";
        Check(!link.UsesShellActivation(), "explicit game process binding retained");
        Check(!new LibraryEntry { Target = @"C:\Games\Game.exe" }.UsesShellActivation() &&
              !new LibraryEntry { Target = "steam://rungameid/42" }.UsesShellActivation(), "game EXE and Steam unchanged");

        var method = typeof(XInputGamepad).GetMethod("BackgroundButtons", BindingFlags.Static | BindingFlags.NonPublic)!;
        bool Guide(int mask) => (Convert.ToInt32(method.Invoke(null, [Enum.ToObject(method.ReturnType, mask)])) & 0x400) != 0;
        Check(!Guide(16) && !Guide(32) && !Guide(48) && Guide(0x400), "View + Menu is reserved for Steam, Guide remains available");
        var sony = typeof(XInputGamepad).GetMethod("SonyButtons", BindingFlags.Static | BindingFlags.NonPublic)!;
        Check(Convert.ToInt32(sony.Invoke(null, [1u << 12, 65535u, 32768u, 32768u])) == 0x400,
            "Sony PS button maps to Guide");

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var shell = new TestWindow();
        app.Startup += async (_, _) =>
        {
            await CheckGameSessionAsync();
            using (var program = new ProgramReturn(shell))
            {
                var returned = program.WaitAsync();
                shell.Leave();
                Check(!returned.IsCompleted, "another window still active");
                shell.Reactivate();
                await returned.WaitAsync(TimeSpan.FromSeconds(1));
                Check(program.LeftShell, "Alt+Tab restores without waiting for process exit");
            }
            using (var program = new ProgramReturn(shell))
            {
                var returned = program.WaitAsync();
                program.Return();
                program.Return();
                await returned.WaitAsync(TimeSpan.FromSeconds(1));
                Check(returned.IsCompletedSuccessfully, "explicit return is idempotent");
            }
            shell.Close();
            app.Shutdown();
        };
        app.Run();
    }

    private static async Task CheckGameSessionAsync()
    {
        var root = Directory.CreateTempSubdirectory("AllyShell-GameTest-");
        var marker = Path.Combine(root.FullName, "launches");
        Environment.SetEnvironmentVariable("ALLYSHELL_DATA_ROOT", root.FullName);
        if (!AllyShellPaths.PlaytimeFile.StartsWith(root.FullName + Path.DirectorySeparatorChar))
            throw new Exception("Session test is not isolated");
        var session = new GameSessionService { LaunchTimeout = TimeSpan.FromSeconds(4) };
        var entry = new LibraryEntry
        {
            Target = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe"),
            Arguments = $"--game-probe \"{marker}\"", Category = "game", Kind = ShortcutKind.Exe
        };
        var first = session.LaunchAndTrackAsync(entry, default);
        try
        {
            for (var n = 0; n < 4; n++)
                if (await session.LaunchAndTrackAsync(entry, default)) throw new Exception("Duplicate accepted");
            for (int n = 0; n < 80 && (!File.Exists(marker) || session.State != GameSessionState.Running); n++)
                await Task.Delay(50);
            var pid = int.Parse(File.ReadAllLines(marker).Single());
            Check(session.TracksProcess(pid) && !session.TracksProcess(Environment.ProcessId),
                "one direct EXE tracked without a working directory, unrelated windows excluded");
            File.WriteAllText(marker + ".done", "");
            Check(await first.WaitAsync(TimeSpan.FromSeconds(5)) && !session.TracksProcess(pid) &&
                session.State == GameSessionState.Idle, "game exit releases tracking and launch guard");
        }
        finally
        {
            File.WriteAllText(marker + ".done", "");
            await first;
            root.Delete(true);
        }
    }
}
