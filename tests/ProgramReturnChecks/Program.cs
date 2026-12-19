using System.Reflection;
using System.Windows;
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
    private static void Main()
    {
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
        Check(!Guide(16) && !Guide(32) && Guide(48) && Guide(0x400), "View + Menu and Guide, no single-button wake");

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var shell = new TestWindow();
        app.Startup += async (_, _) =>
        {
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
}
