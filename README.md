# AllyShell

AllyShell is a controller-first Windows game launcher with a PlayStation 3-inspired XMB interface. It combines the MaXMB HTML/CSS/JavaScript/WebGL2 frontend with a .NET 10 WPF host and WebView2 backend services.

The project is primarily developed for handheld Windows PCs such as the ASUS ROG Ally, but it can run on a regular 64-bit Windows PC as well.

## Highlights

- Controller-first XMB navigation with keyboard support, including direct DualShock 4 input and Steam Input's XInput compatibility layer
- Steam discovery and persistent manually added games
- Home Continue and Last Played ordering
- SteamGridDB artwork search, automatic scraping and manual selection
- Optional RAWG artwork fallback
- Local game theme music with fade, loop and lifecycle handling
- Optional online game-theme search and playback through the bundled `yt-dlp` executable
- Per-game music assignment, manual media URLs and local audio files
- Full-screen external game lifecycle and return-to-XMB handling
- Self-contained `win-x64` publishing and a standalone installer project
- Controller-friendly GitHub release checks and in-place updates

## Paste shortcuts from JSON

Open **Settings → Menu Management → JSON ile Kısayol Ekle**. Press **X** to preview the clipboard, or paste into the editor with **Ctrl+V** and press **Ctrl+Enter**. Check the destinations before pressing **A** to save. **B** returns to editing or exits. Importing never launches a shortcut.

```json
[
  { "name": "YouTube", "target": "https://www.youtube.com", "category": "tvvideo" },
  { "name": "Ekran Ayarları", "target": "ms-settings:display", "category": "home" }
]
```

For generated shortcuts, request a JSON object or an array of up to 50 objects with required string fields `name` and `target`. A `shortcuts` array inside a single wrapper object and Markdown JSON blocks also work. The input limit is 65,536 characters.

- Optional fields include `description`, `category`, `kind`, `arguments`, `music`, `previewVideo` and `artwork`. The category defaults to `network`. Other categories are `home`, `photo`, `music`, `video`, `tvvideo` and `game`.
- The target determines the kind. Use HTTP(S) URLs (`WebUrl` or `ChromeApp`), existing local Windows programs or shortcuts (`Exe` or `Lnk`), or supported app links (`Uri`) such as `ms-settings:display`, `spotify:`, `netflix:`, `steam://rungameid/123` and `shell:AppsFolder\\PackageFamily!App`. App links require a matching installed handler. The game category requires an executable or Windows shortcut.
- Use forward slashes in file paths, e.g. `%SystemRoot%/System32/notepad.exe`. Other supported prefixes include `%USERPROFILE%`, `%APPDATA%`, `%LOCALAPPDATA%`, `%ProgramFiles%`, `%ProgramFiles(x86)%`, `%ProgramData%` and `%PUBLIC%`.
- For EXE and LNK targets, `arguments` (or `args`) accepts a Windows command line or a string array. Arrays automatically quote each argument, including paths with spaces. Check all arguments before accepting a shortcut. They take effect when you launch it.
- The preview skips the same target with the same arguments in the same category. Invalid entries stop the whole batch. Existing entries stay intact.

### Shortcut media

Replace the illustrative links below with real HTTPS media URLs before importing.

```json
{
  "name": "Example",
  "target": "C:/Games/Example/Example.exe",
  "category": "game",
  "arguments": ["-fullscreen", "-profile", "Living Room"],
  "music": "https://example.org/theme.mp3",
  "previewVideo": "https://example.org/preview.mp4",
  "artwork": {
    "icon": "https://example.org/icon.png",
    "cover": "https://example.org/cover.jpg",
    "verticalCover": "https://example.org/portrait.jpg",
    "background": "https://example.org/hero.webp",
    "logo": "https://example.org/logo.png"
  }
}
```

Use direct image files from Steam, SteamGridDB or another image host. A game page URL cannot serve as artwork. The XMB tile uses the first available image in icon, cover, logo, vertical cover order. The background appears on selection. Artwork fields can also be placed at the top level. `hero` is an alias for `background`.

Both `music` and `previewVideo` accept YouTube watch, youtu.be and Shorts links. Direct music files include MP3, M4A, WAV and OGG. Muted looping previews support MP4, WebM, M4V and GIF. `preview` and `video` also work as field names. Remote media loads as needed after import, so availability depends on the host, network and supported formats. Keep credentials and private links out of JSON.

## Updates

Download [AllyShell-Setup.exe](https://github.com/VolkanDemir74/AllyShell-XMB/releases/latest/download/AllyShell-Setup.exe). Exit AllyShell from the system tray, run the installer, choose **Kur**, then **Başlat**. The installer contains the full Windows x64 application and .NET runtime. It installs under `%LOCALAPPDATA%\Programs\AllyShell` and creates desktop and Start menu shortcuts. User settings and game data remain in `%LOCALAPPDATA%\AllyShell`.

After the intro AllyShell checks GitHub for the latest stable release. A failed background check stays silent. To check manually, open **Settings → Yazılım Hakkında → Güncellemeleri Kontrol Et**. Choose **Güncelle** with left/right and A, or press B to defer. You can cancel while downloading. The package is checked against the GitHub asset size and SHA-256 digest, then installed after AllyShell closes. AllyShell restarts automatically. Keep the device powered on until it returns.

For each release, raise the three-part version in `AllyShell.UI.csproj` and tag the same source as `vX.Y.Z`. Attach `AllyShell-Setup.exe` for manual installation and keep `AllyShell-win-x64.zip` as the payload for the in-app updater. The updater requires this exact ZIP name and the executable at its root.

## Returning to the menu

On the ROG Ally (RC71L) and Ally X (RC72LA), press the right **Armoury Crate** button to open HOME in a tracked game or browser app. Press it again to resume. From the desktop it brings AllyShell forward, including from the system tray. The left button still opens Command Center.

This mapping is enabled by default on supported models. Turn it off under **Settings → Gamepad and Key Bindings → ROG Ally - Armoury Crate Button as HOME**, or fully exit AllyShell to restore the ASUS button handler. Closing to the tray keeps the mapping active. The integration uses ASUS System Control Interface events and temporarily stops the current session’s ASUS keyboard shortcut task. Other ASUS on-screen indicators or shortcuts may be affected. It leaves services and startup settings unchanged.

In a browser app such as LANtern, press **B** to resume, choose **XMB’ye dön** to leave the window running, or select **Uygulamayı kapat** and confirm to close the tracked window. If the browser window cannot be identified, the shortcut returns to the XMB without closing anything. **Ctrl + Alt + Home** also opens HOME during a game or browser session.

Windows app shortcuts and browser apps keep the XMB available in Alt+Tab. Returning focus to AllyShell restores input without waiting for a background process to exit. For a game that needs in-game HOME and process tracking, add its game executable or use a Steam game entry.

## Game theme music

Local audio files are supported directly. The optional online provider uses `yt-dlp` to search for a game theme, resolve a temporary media stream and pass it to AllyShell's existing WebView2 audio channel. Media IDs are retained, while temporary stream URLs are kept only in memory and resolved again after expiration.

`yt-dlp` is an external project and this integration is not an official YouTube API or YouTube product. Availability may change when providers, formats or access rules change. Only use online media when you have permission to access and play it, and comply with the relevant provider terms and local law. AllyShell does not require permanent downloads for online playback; optional local files remain the supported offline path.

## Requirements

- Windows 10 or Windows 11, 64-bit
- Microsoft Edge WebView2 Runtime
- Internet access for GitHub updates and optional online artwork/music features
- API credentials entered by the user for services that require them, such as SteamGridDB or RAWG

The self-contained Release publish includes the .NET runtime. Secrets and user data are stored outside the application package and are not committed to this repository.

## Build

Install a .NET 10 SDK, then run:

```powershell
dotnet restore .\AllyShell.sln
dotnet build .\AllyShell.sln -c Release
```

Create the clean self-contained Windows publish with:

```powershell
dotnet publish .\src\AllyShell.UI\AllyShell.UI.csproj `
  -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false `
  -o .\artifacts\AllyShell-win-x64
```

The repository policy allows only the full publish directory above. Delta packages, build manifests and automatic deployment to a ROG Ally are intentionally not part of the publish workflow.

## Installer

After checking the clean publish for personal or runtime data, package it with PowerShell 7:

```powershell
./scripts/Package-Setup.ps1
```

The script builds a single self-contained `artifacts/AllyShell-Setup.exe`. It verifies the embedded ZIP and tests installation and reinstallation in an isolated temporary folder. It leaves the clean application publish intact.

## User data and credentials

Runtime state is kept under `%LOCALAPPDATA%\AllyShell`. Repository ignore rules exclude local environment files, API keys, settings, library data, logs, browser profiles, artwork, themes and sound packs. Do not add those files to issues or commits.

## Project layout

- `src/AllyShell.UI` — WPF application, WebView2 host and frontend bridge
- `src/AllyShell.Core` — library, settings, integrations and persistence services
- `Assets/Frontend/MaXMB` — adapted MaXMB frontend snapshot
- `installer/AllyShell.Installer` — standalone Windows installer
- `scripts` — local install and remote-debug helpers
- `docs/MAXMB_WEBVIEW_MIGRATION.md` — implementation and migration notes
- `tools/yt-dlp.exe` — external resolver executable included in published builds

## Credits and licensing

Thanks to [Yng314](https://github.com/Yng314) for documenting the ROG Ally’s hardware button events and showing how to preserve Command Center in [ROG Ally Armoury Crate Button to Steam](https://github.com/Yng314/rog-ally-armoury-crate-button-to-steam).

AllyShell is a fork-derived project built on [MaXMB](https://github.com/MaxiBono/MaXMB). The original MaXMB copyright and MIT license are retained in `LICENSE` and `Assets/Frontend/MaXMB/LICENSE.MaXMB.txt`.

Bundled dependencies and adapted components retain their own licenses. `yt-dlp` is distributed under its upstream license. PlayStation names, visual identity, fonts, icons, sounds and other third-party assets belong to their respective owners and are not granted by the MaXMB MIT license. Verify redistribution rights before publishing third-party asset packages or releases.

This project is community-made and is not affiliated with or endorsed by Sony, Valve, ASUS, Google, YouTube or the artwork providers.

## Disclaimer

AllyShell is an independent, community-made fan project. It is not affiliated with, endorsed by, sponsored by or approved by Sony Interactive Entertainment, Sony Group Corporation, Valve Corporation, ASUS or their affiliates.

“PlayStation”, “PS3”, “PlayStation Network”, “PSN”, “DualShock”, “DualSense”, the PlayStation logos and the PlayStation shape symbols are trademarks or registered trademarks of Sony Interactive Entertainment Inc. or its affiliates.

This repository contains or references visual and audio assets inspired by or originating from the PlayStation 3 system, including interface icons, logos, sounds and fonts. These assets remain the property of their respective owners and are not covered by the MaXMB MIT License or by any license granted for AllyShell's original source code.

The included SCE-PS3 Rodin font files are associated with the PlayStation 3 interface and remain subject to the rights of their respective owners, including Fontworks Inc. and Sony Interactive Entertainment where applicable.

Third-party games, artwork, music, fonts, icons, sounds and trademarks belong to their respective owners. AllyShell includes no playable games, console firmware or authorization to redistribute copyrighted third-party media.

Users and distributors are responsible for ensuring that their use and distribution of third-party assets complies with the applicable licenses, provider terms and local law.
