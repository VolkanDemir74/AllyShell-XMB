using System.Windows;
using System.Windows.Input;
using AllyShell.Core.Integrations;
namespace AllyShell.UI;
public partial class SteamGridDbBrowserWindow : Window
{
 public SteamGridDbArtwork? SelectedArtwork=>Images.SelectedItem as SteamGridDbArtwork;
 public SteamGridDbBrowserWindow(IReadOnlyList<SteamGridDbArtwork> artwork){InitializeComponent();Images.ItemsSource=artwork;Status.Text=artwork.Count==0?"Uygun statik görsel bulunamadı.":"";if(artwork.Count>0)Images.SelectedIndex=0;Loaded+=(_,_)=>Images.Focus();}
 private void OnKeyDown(object sender,KeyEventArgs e){if(e.Key==Key.Escape){DialogResult=false;Close();}else if(e.Key==Key.Enter&&SelectedArtwork is not null){DialogResult=true;Close();}}
}
