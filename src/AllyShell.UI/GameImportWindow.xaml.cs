using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using AllyShell.Core.Library;
using Microsoft.Win32;

namespace AllyShell.UI;

public partial class GameImportWindow : Window
{
    private readonly MainWindow _shell;
    private bool _busy;

    public GameImportWindow(MainWindow shell)
    {
        _shell = shell;
        InitializeComponent();
    }

    private void OnDragFiles(object sender, DragEventArgs e)
    {
        e.Effects = !_busy && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? e.AllowedEffects & DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDropFiles(object sender, DragEventArgs e)
    {
        OnDragFiles(sender, e);
        if (e.Effects != DragDropEffects.None && e.Data.GetData(DataFormats.FileDrop) is string[] files)
            await ImportAsync(files);
    }

    private async void OnBrowse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "Oyunlara ekle", Filter = "Kısayollar ve programlar|*.lnk;*.url;*.exe",
            Multiselect = true, DereferenceLinks = false
        };
        if (picker.ShowDialog(this) == true) await ImportAsync(picker.FileNames);
    }

    private async Task ImportAsync(string[] files)
    {
        if (_busy) return;
        _busy = true;
        Browse.IsEnabled = Return.IsEnabled = false;
        Status.Text = $"{files.Length} dosya inceleniyor…";
        try
        {
            var result = await Task.Run(() => new ShortcutImport(new LibraryRepository()).AddGameFilesAsync(files));
            Status.Text = $"{result.Added} eklendi · {result.Duplicates} zaten mevcut · {result.Skipped.Count} atlandı";
            if (result.Copies.Count > 0)
                Status.Text += "\nKopyası saklanan kısayollar\n" + string.Join("\n", result.Copies);
            if (result.Skipped.Count > 0)
                Status.Text += "\nOkunamayan veya desteklenmeyen dosyalar\n" + string.Join("\n", result.Skipped);
            if (result.Added > 0) _shell.GameFilesAdded();
        }
        catch (Exception ex) { Status.Text = $"Ekleme tamamlanamadı. {ex.Message}"; }
        finally
        {
            _busy = false;
            Browse.IsEnabled = Return.IsEnabled = true;
        }
    }

    private void OnClosingWindow(object? sender, CancelEventArgs e) => e.Cancel = _busy && !_shell.AllowExit;
    private void OnShortcut(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); }
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnReturn(object sender, RoutedEventArgs e) { Close(); _shell.ShowShell(); }
}
