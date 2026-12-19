#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$app = Join-Path $root 'artifacts/AllyShell-win-x64'
$zip = "$app.zip"
$project = Join-Path $root 'installer/AllyShell.Installer'
$bundle = Join-Path $project 'obj/Release/net10.0-windows/win-x64'
$setup = Join-Path $bundle 'AllyShell-Setup.exe'
$version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $app 'AllyShell.UI.dll')).Version.ToString(3)

foreach ($file in 'AllyShell.UI.exe','AllyShell.Core.dll','coreclr.dll','hostfxr.dll','Assets/Frontend/MaXMB/index.html') {
    if (!(Test-Path -LiteralPath (Join-Path $app $file) -PathType Leaf)) { throw "Missing release file: $file" }
}
$forbidden = '(?i)(^|[\\/])(Artwork|WebView2|EBWebView|WebApps|Cache|Logs|Themes|SoundPacks|Updates|User Data)([\\/]|$)|(^|[\\/])(\.env.*|.*\.(key|log|db|sqlite|pdb|pem|pfx)|.*settings\.json|.*profile\.json|library\.json|playtime\.json|shortcuts\.json|Cookies|AllyShell-Setup\.exe)$'
foreach ($entry in Get-ChildItem -LiteralPath $app -Force -Recurse) {
    $relative = [IO.Path]::GetRelativePath($app, $entry.FullName)
    if ($entry.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $relative -match $forbidden) {
        throw "Unexpected publish content: $relative"
    }
}

$pending = Join-Path ([IO.Path]::GetDirectoryName($zip)) ([IO.Path]::GetRandomFileName())
try {
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $pending, [IO.Compression.CompressionLevel]::Optimal, $false)
    dotnet run --project "$root/tests/UpdateChecks" -c Release -- $pending $version
    if ($LASTEXITCODE) { throw 'Update payload checks failed.' }
    [IO.File]::Move($pending, $zip, $true)
} finally {
    if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
}

dotnet msbuild "$project/AllyShell.Installer.csproj" -restore '-t:Build,ComputeFilesToPublish' `
    -p:Configuration=Release -p:RuntimeIdentifier=win-x64 "-p:Version=$version" "-p:PublishDir=$bundle/"
if ($LASTEXITCODE) { throw 'Installer build failed.' }
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
$check = Start-Process -FilePath $setup -ArgumentList '--verify',$digest -WindowStyle Hidden -Wait -PassThru
if ($check.ExitCode) { throw 'Installer self-test failed.' }
Copy-Item -LiteralPath $setup -Destination "$root/artifacts/AllyShell-Setup.exe" -Force
Get-FileHash -LiteralPath "$root/artifacts/AllyShell-Setup.exe" -Algorithm SHA256
