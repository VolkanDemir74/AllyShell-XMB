using System.Windows;

namespace AllyShell.UI.Updates;

public partial class InstallWindow : Window
{
    public InstallWindow()
    {
        InitializeComponent();
    }

    internal void Run(Action<IProgress<int>> install)
    {
        Exception? failure = null;
        var busy = true;
        Closing += (_, e) => e.Cancel = busy;
        ContentRendered += async (_, _) =>
        {
            var progress = new Progress<int>(value =>
            {
                FillBar.Width = 690 * value / 100.0;
                Percent.Text = $"%{value}";
                if (value == 100) TitleLabel.Text = "AllyShell yeniden başlatılıyor…";
            });
            try { await Task.Run(() => install(progress)); }
            catch (Exception ex) { failure = ex; }
            finally { busy = false; Close(); }
        };
        ShowDialog();
        if (failure != null) throw failure;
    }
}
