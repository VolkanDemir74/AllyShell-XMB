param([string]$PackagePath = (Join-Path $PSScriptRoot "AllyShell-win-x64.zip"))

$ErrorActionPreference = "Stop"
$installDir = Join-Path $env:LOCALAPPDATA "Programs\AllyShell"
$startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$desktopDir = [Environment]::GetFolderPath("Desktop")

if (-not (Test-Path -LiteralPath $PackagePath)) { throw "Installer payload was not found." }
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Expand-Archive -LiteralPath $PackagePath -DestinationPath $installDir -Force

$exe = Join-Path $installDir "AllyShell.UI.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "AllyShell executable was not installed." }

$shell = New-Object -ComObject WScript.Shell
foreach ($shortcutPath in @((Join-Path $startMenuDir "AllyShell.lnk"), (Join-Path $desktopDir "AllyShell.lnk"))) {
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $installDir
    $shortcut.Description = "AllyShell"
    $shortcut.Save()
}

Start-Process -FilePath $exe
