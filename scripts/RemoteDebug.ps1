[CmdletBinding()]
param(
  [ValidateSet('Deploy','Stop','Build','Status','Attach')][string]$Action = 'Deploy',
  [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$computer = 'LAPTOP-N2B9AE55'
$remoteRoot = 'C:\AllyShellDebug'
$share = '\\LAPTOP-N2B9AE55\AllyShellDebug'
$configuration = 'RemoteDebug'
$solution = Join-Path $PSScriptRoot '..\AllyShell.sln'
$output = Join-Path $PSScriptRoot '..\src\AllyShell.UI\bin\RemoteDebug\net10.0-windows\win-x64'

function Write-Stage([string]$name, [scriptblock]$action) {
  Write-Host "[$name]" -ForegroundColor Cyan
  try { & $action; Write-Host "  OK" -ForegroundColor Green; return $true }
  catch { Write-Warning "  FAILED: $($_.Exception.Message)"; return $false }
}
function Test-Remote {
  try { $ping = Test-Connection $computer -Count 1 -Quiet -ErrorAction Stop } catch { throw "Cihaz ping kontrolü başarısız: $($_.Exception.Message)" }
  if (-not $ping) { throw "Cihaz erişilemiyor: $computer" }
  if (-not (Test-Path $share)) { throw "Ağ paylaşımı erişilemiyor: $share" }
  if (-not (Test-NetConnection $computer -Port 4026 -InformationLevel Quiet)) { throw "Remote Debugger portu kapalı: $computer`:4026" }
}
function Stop-Remote {
  # WinRM mevcutsa aktif kullanıcı oturumunda çalışan AllyShell kapatılır.
  if (-not (Get-Command Invoke-Command -ErrorAction SilentlyContinue)) { throw 'PowerShell remoting bulunamadı' }
  Invoke-Command -ComputerName $computer -Authentication Negotiate -ScriptBlock { Get-Process AllyShell -ErrorAction SilentlyContinue | Stop-Process -Force }
}
function Build-Local {
  dotnet build $solution -c $configuration -p:Platform=x64
  if ($LASTEXITCODE -ne 0) { throw "Build başarısız: $LASTEXITCODE" }
}
function Copy-Remote {
  # /E copies new/changed files without deleting remote-only user data.
  $args = @($output, $share, '/E', '/FFT', '/Z', '/XA:H', '/XD', 'Cache', 'Logs', 'Themes', 'SoundPacks', 'Artwork', 'Updates', 'WebView2', 'EBWebView', 'WebApps', '/XF', 'settings.json', 'frontend-settings.json', 'frontend-profile.json', 'library.json', 'shortcuts.json', 'playtime.json', '/NFL', '/NDL', '/NP')
  & robocopy @args
  if ($LASTEXITCODE -gt 7) { throw "Robocopy başarısız: $LASTEXITCODE" }
}
function Start-Remote {
  Invoke-Command -ComputerName $computer -Authentication Negotiate -ScriptBlock { param($root) Start-Process -FilePath (Join-Path $root 'AllyShell.UI.exe') -WorkingDirectory $root } -ArgumentList $remoteRoot
}
switch ($Action) {
  'Status' { Test-Remote; Write-Host "Device, share ve debugger portu erişilebilir."; break }
  'Stop' { Stop-Remote; break }
  'Build' { Build-Local; break }
  'Attach' { Write-Host 'Visual Studio: Debug > Attach to Process > Connection type: Remote (Windows Authentication) > LAPTOP-N2B9AE55:4026 > AllyShell.UI.exe'; break }
  'Deploy' {
    if (-not (Write-Stage 'Remote durum' { Test-Remote })) { exit 2 }
    if (-not (Write-Stage 'Önceki instance durdurma' { Stop-Remote })) { exit 3 }
    if (-not $SkipBuild -and -not (Write-Stage 'Local RemoteDebug build' { Build-Local })) { exit 4 }
    if (-not (Write-Stage 'Robocopy aktarımı' { Copy-Remote })) { exit 5 }
    if (-not (Write-Stage 'Aktif kullanıcı oturumunda başlatma' { Start-Remote })) { exit 6 }
    Write-Host 'Deploy tamamlandı. Visual Studio’da Attach to Process ile remote debugger’a bağlanın.' -ForegroundColor Green
  }
}
