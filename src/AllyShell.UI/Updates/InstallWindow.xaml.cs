using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AllyShell.UI.Updates;

public partial class InstallWindow : Window
{
    public InstallWindow()
    {
        InitializeComponent();
    }

    internal void SetTheme(byte[] frame)
    {
        using var stream = new System.IO.MemoryStream(frame);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        Background = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
        FallbackHeader.Visibility = Visibility.Collapsed;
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
