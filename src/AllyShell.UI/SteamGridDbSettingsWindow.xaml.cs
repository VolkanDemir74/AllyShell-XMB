using System.Diagnostics;
using System.Windows;
using AllyShell.Core.Integrations;
namespace AllyShell.UI;
public partial class SteamGridDbSettingsWindow : Window
{
 public SteamGridDbSettingsWindow(){InitializeComponent();}
 private async void SaveAndTest(object sender,RoutedEventArgs e){if(string.IsNullOrWhiteSpace(ApiKey.Password)){Status.Text="API anahtarı gerekli.";return;}IsEnabled=false;using var service=new SteamGridDbService();service.SetApiKey(ApiKey.Password);var ok=await service.TestAsync();Status.Text=ok?"Bağlantı başarılı.":"Bağlantı başarısız veya anahtar geçersiz.";IsEnabled=true;}
 private void OpenKeyPage(object sender,RoutedEventArgs e)=>Process.Start(new ProcessStartInfo("https://www.steamgriddb.com/profile/preferences"){UseShellExecute=true});
}
