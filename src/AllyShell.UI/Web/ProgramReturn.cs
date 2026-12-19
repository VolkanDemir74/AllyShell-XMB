using System.Windows;

namespace AllyShell.UI.Web;

// Keep the shell in Alt+Tab while the external window has focus. A browser
// process may live on after the last app window closes, or exit at handoff.
internal sealed class ProgramReturn : IDisposable
{
    private readonly Window _shell;
    private readonly TaskCompletionSource _returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _left;
    internal bool LeftShell => _left;

    internal ProgramReturn(Window shell)
    {
        _shell = shell;
        _left = !shell.IsActive;
        shell.Deactivated += Left;
        shell.Activated += Activated;
        shell.Closed += Closed;
    }

    private void Left(object? sender, EventArgs args) => _left = true;
    private void Activated(object? sender, EventArgs args)
    {
        if (_left) Return();
    }
    private void Closed(object? sender, EventArgs args) => Return();
    internal void Return() => _returned.TrySetResult();

    internal async Task WaitAsync()
    {
        // A broken shortcut or blocked launch might never take focus.
        if (await Task.WhenAny(_returned.Task, Task.Delay(5000)) != _returned.Task && !_left && _shell.IsActive)
            Return();
        await _returned.Task;
    }

    public void Dispose()
    {
        _shell.Deactivated -= Left;
        _shell.Activated -= Activated;
        _shell.Closed -= Closed;
    }
}
