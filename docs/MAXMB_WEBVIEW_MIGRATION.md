# MaXMB WebView2 migration

AllyShell keeps its .NET 10 backend and hosts the MaXMB 2.0.0 frontend in WPF
WebView2. The untouched MaXMB checkout at `../AllyShell-XMB` remains the working
reference and upstream source. Rust/Tauri is not a runtime or build dependency
of the resulting AllyShell application.

## First integration slice

- `Assets/Frontend/MaXMB` is a vendored frontend snapshot. The upstream MIT
  license is copied beside it as `LICENSE.MaXMB.txt`.
- WebView2 serves that snapshot through `https://allyshell.local`; it is not
  granted arbitrary local file access.
- `allyshell-host.js` implements request IDs, async responses, ten-second
  timeouts and backend events over `window.chrome.webview.postMessage`.
- `WebViewBridge` accepts only an explicit command allowlist. Unknown commands
  fail closed. It currently provides app information, logging, page liveness,
  fullscreen control and application exit.
- Commands not yet ported continue through MaXMB's built-in browser-preview
  model. This keeps the complete XMB, WebGL2 wave, themes and menus visible
  without pretending that unsupported Rust features work.
- The C# reader combines XInput with direct Windows joystick input for
  DualShock 4 and DualSense. Windows.Gaming.Input remains available as a
  fallback. The host sends `xmb-pad` events and suppresses browser gamepad
  actions to prevent double navigation. To isolate a physical controller,
  open Gamepad and Key Bindings → Controller Selection and choose Direct.
- The hidden WPF menu accepts input only if the WebView host failed to start
  and was collapsed. The frontend consumes startup presses until release.

## Backend command inventory

MaXMB centralizes normal backend calls in `src/js/api.js`. The initial groups
for the .NET port are:

1. Existing service adapters: `scan_library`, `launch_game`, game-exit events,
   settings persistence, autostart, fullscreen and quit.
2. Small .NET adapters: users, safe pickers, content paths, fonts, themes,
   screenshots and cache maintenance.
3. New implementations: secure asset/thumb URL handling, custom sections and
   MaXMB-compatible game metadata editing.
4. Deferred: PSN-local accounts, trophies, Steam Friends, RPCS3/P3T, advanced
   media transcoding and the LibreWolf browser extension.

The next production slice should add a restricted asset URI resolver first,
then adapt `scan_library` and `launch_game` to the existing
`SteamGameDiscovery` and `GameSessionService` classes.

## Windows content slice

- The frontend automatically loads one persistent `windows-local` profile and
  opens Home. Login, account creation, PSN and Friends columns are not part of
  the active navigation model.
- Categories are Home, Settings, Photo, Music, Video, TV/Video Services, Game,
  Network and System. PS3-only game/video/network placeholders were removed.
- Steam discovery and launch/session tracking use the existing C# services.
  Artwork is exposed through opaque, registered `https://allyshell.asset/`
  tokens; arbitrary filesystem paths cannot be requested by JavaScript.
- WebView mode has one audio owner: MaXMB `audio.js`. The legacy WPF sound
  player remains available only as fallback when WebView initialization fails.
- System sleep/restart/shutdown/exit actions use XMB confirmations and execute
  only through the C# command allowlist.
- Advanced category visibility/reordering, manual launcher editing, status-bar
  telemetry and non-Steam source discovery remain later backend slices.

## Backend reliability and menu management

- Audio diagnostics in Debug/RemoteDebug record timestamp, role, asset, source,
  input, playback mechanism, request count and whether playback occurred.
- Chromium no longer queues Web Audio sources while its context is suspended.
  Input explicitly unlocks the context before dispatch, and host input is
  deduplicated against a matching WebView keyboard event.
- AllyShell uses one boot sound (`coldboot`). MaXMB's separate console-startup
  layer is migrated off, preventing the former two-stage startup audio.
- The WPF preparation label was removed. WebView2 shows black until MaXMB's
  authentic intro owns the startup experience.
- YouTube opens in an isolated WebView2 profile with no AllyShell bridge.
  Right from Search selects Sign in in the top bar. Left returns to Search.
  A selects or pauses. B goes back and stays on YouTube at the root.
  Start (Options on PlayStation) exits to the XMB. Y opens the MaXMB
  keyboard, where Start submits the search and B cancels it.
  Mouse input stays active. The cursor appears on right-stick or touchpad
  movement and hides after five seconds of inactivity, without disabling
  clicks. Native DualShock 4 / DualSense touch requires Auto
  or Sony Direct and full USB or extended Bluetooth reports. LT / L2
  clicks and RT / R2 right-clicks inside the video browser. The Options
  menu retains Open in Browser for the existing Chrome/Edge profile.
  Internet actions still use the Chrome/Edge app-mode launcher.
- Game Library and Artwork → Missing Games offers Select EXE and Remove.
  Both recheck the stored path and the missing state before saving. Remove
  requires confirmation and only removes the selected library record.
- Keyboard preference is persisted as `disabled`, `xmb` or `windows`; the
  default is physical keyboard only. Windows mode invokes the touch keyboard.
- `game_scrape` and `game_art_steam` now use the existing C# SteamGridDB
  service and Steam AppID. Downloaded grid/hero files remain under the user's
  local Artwork directory and are not deployment assets.
- Settings > Menu Management supports persistent category visibility, names,
  order and reset. Home and Settings are always present; hidden categories are
  removed from the navigation array rather than hidden with CSS.

## 2026-11 runtime fault audit

- Settings now have one authority: `%LOCALAPPDATA%/AllyShell/frontend-settings.json`.
  The former per-profile `settingsCopy` restore path was disabled because it
  overwrote newer backend settings during every startup.
- SteamGridDB's UI field (`sgdbKey`) is adapted to the DPAPI secret store used
  by `SteamGridDbService`. Only a mask is returned to JavaScript; changing the
  key takes effect immediately. A real connection-test command is exposed.
- The former `coldboot.ogg` was byte-for-byte the supplied launch sound. The
  `coldboot` role now points to MaXMB's distinct `console_startup.ogg`; launch
  remains independently previewable. Startup sound can be disabled.
- The native controller reader emits press and release edges. Intro skip consumes the press
  and does not re-arm that action until its physical release, rather than using
  a timing debounce.
- External launch state suspends native input, Web Audio and frontend rendering.
  The window is restored, activated and WebView2 is focused when tracking ends.
- Native Windows file and folder pickers are available to the existing intro
  artwork, game-art and game-source screens.

Physical ROG Ally confirmation of focus/desktop-transition behavior remains a
device-side test. A successful build is not treated as physical verification.

## 2026-11-29 sound, SteamGridDB and management completion

- `console_startup.ogg` has no manifest role and its loader returns no buffer;
  buffering/startup callers are disabled. `snd_trophy.wav` has no manifest role,
  popup loader or active trophy-event subscription. The sole intro sound is the
  bundled `coldboot.ogg`, which is not overridable by themes.
- SteamGridDB API requests attach one normalized `Bearer` header per request.
  CDN artwork downloads use a separate unauthenticated `HttpClient`; this fixes
  the observed 401 caused by forwarding API authorization to the CDN. HTTP
  401/403/404/429 errors remain distinct.
- Settings > Menu Management now exposes persistent add/manage/hidden-item
  flows for file, folder, URL, URI and launcher targets. Records use the common
  C# `LibraryRepository` and can be edited, hidden or removed without deleting
  their targets.
- Game options expose slot-based artwork management. Local files are copied to
  user Artwork storage; SteamGridDB search returns all matching results for
  manual selection. Manual artwork remains preferred over automatic downloads.
- Steam games can be pinned and favorited persistently. Native Windows file and
  folder pickers are used by launcher and artwork flows.

## Development

WebView2 Developer Tools are enabled only in `Debug` and `RemoteDebug` builds.
The profile is stored under `%LOCALAPPDATA%/AllyShell/WebView2`, outside the
deployment output and source tree.

## 2026-11-29 scraping, repeat input and portable publishing

- Bulk artwork scraping is an asynchronous, single-instance job. Start returns
  a job ID immediately; progress reports current game, completed, failed and
  remaining counts. Cancellation is explicit and one game's failure does not
  stop later games. SteamGridDB 429 responses honor `Retry-After` with bounded
  retries.
- SteamGridDB grids are restricted to horizontal 920x430/460x215 assets and
  sorted with 920x430 first. Portrait covers are never selected as the XMB
  horizontal grid. RAWG is an optional Hero/background-only fallback.
- Artwork provider enablement/order and provider keys persist in settings;
  SteamGridDB, RAWG and TheGamesDB keys are stored in separate DPAPI files.
- Native XInput owns directional repeat: 300 ms initial delay, 82 ms repeat,
  accelerating to 55 ms after 1.4 s. Only D-pad directions repeat; release
  stops immediately and the existing release-to-rearm barrier remains.
- Manual game creation is visible at the top of Game and in Settings > Menu
  Management. It requires only the selected local executable, not recognition
  or an online database match.
- `ALLYSHELL_DATA_ROOT` allows isolated persistence tests without touching real
  user data. After initial default materialization, a full restart preserved an
  identical, valid frontend settings file.
- `snd_trophy.wav`, the common misspelling `snd_tropht.wav`, and
  `console_startup.ogg` are excluded from active sources and clean publish
  output. The only boot role remains `coldboot.ogg`.
- A separate startup race was found in the WPF fallback: before WebView2's
  navigation-completed event, `_webFrontendReady` was still false and the XMB
  sound pack emitted its `Startup -> unlock.ogg` mapping. Fallback ownership is
  now decided when WebView2 initializes, the WPF Startup call is removed, and
  `unlock.ogg` is excluded from active/published assets.

## 2026-11-29 menu usability and backend fixes

- Game Settings now uses the requested order and neutral “Start Game Art
  Scraping” label. Artwork reset supports automatic-only and confirmed all-art
  scopes, invalidates asset mappings, refreshes the game column immediately,
  and is blocked while scraping is active. A per-game reset is available from
  the classic Options panel.
- Game Art Databases is split into Enabled Providers and Scrape Order submenus.
  Provider order is changed with Move Up/Move Down inside each provider; the
  unimplemented TheGamesDB provider is no longer presented as operational.
- Manual SteamGridDB search now accepts an editable name or Steam AppID and
  uses the same C# service and DPAPI secret store as connection testing and
  bulk scraping. No API key is sent to JavaScript.
- Add/Edit Menu Item is an XMB list editor. Item type, category, source and
  launch choices use selection panels; target selection uses native Windows
  file/folder pickers; launch and artwork settings are separate submenus; Save
  and Cancel remain visible list actions.
- Exit AllyShell now reads the confirmation result object correctly. Shutdown
  stops new input, cancels active work, suspends frontend audio/rendering,
  disposes WebView2, closes the window and calls `Application.Shutdown()`.
- NuGet user configuration was left untouched. Builds use the repository's
  isolated CLI home and existing `NuGet.Config`.

## 2026-11-29 library synchronization stabilization

- `scan_library` is now the authoritative merged game snapshot: discovered
  Steam titles and persistent manual game/launcher records are returned
  together. A game-column refresh can no longer replace manual records with a
  Steam-only response, and stale overlapping refresh responses are discarded.
- The transient Add Game Manually row was removed from the Game data model.
  Both Settings entry points use the same persistent menu-item editor.
- Artwork reset now records a persistent automatic-art suppression flag,
  clears slot provenance, managed provider files, thumbnail mappings and
  WebView asset mappings. Automatic-only reset preserves Manual and explicitly
  selected SteamGridDB slots; all reset removes managed copies without touching
  users' original external files. A later scrape clears suppression when it
  stores new automatic artwork metadata.
- Native .NET file/folder picker bridge calls no longer use the normal ten
  second request timeout. While a picker is open, XMB input is suspended; user
  cancellation returns normally and focus is restored after the dialog closes.
- The WebView entry document and host transport now carry an explicit frontend
  revision query. This prevents an older cached `allyshell-host.js` (which still
  imposed the ten-second picker timeout) from surviving an in-place update.

## 2026-11-29 game lifecycle, history, and theme music

- The black return screen was caused by the restore callback subscribing only
  through Tauri. The .NET WebView2 `game-exited` and `external-state=false`
  paths now invoke one idempotent restore routine that removes the fade layer,
  exits game mode, resumes audio/WebGL, refreshes history-backed columns and
  restores input without replaying coldboot.
- Play history is committed only after a real process is tracked. Last-played
  time, session count and elapsed seconds share the existing `playtime.json`;
  Game sorting and Home Continue consume that same backend snapshot. Default
  ordering is Last Played and failed launches no longer update history.
- Game Music Management persists local files or permitted direct stream URLs
  per library entry. Automatic/manual search uses iTunes Search preview URLs;
  YouTube audio extraction is intentionally unsupported. Preview playback uses
  the existing audio channel, dwell cancellation and single-preview ownership.
- Global theme-music settings, bulk metadata scraping and automatic/manual
  reset are integrated with the existing settings and scrape progress systems.
  No online music files are downloaded by the bulk job.
- Design references were reviewed from their official GitHub repositories:
  `OMGDuke/SDH-GameThemeMusic`, `symonbaikov/DeckyThemeMusic`, and
  `aHuddini/UniPlaySong`. No source code or bundled dependency was copied.

## 2026-11-29 startup loading recovery

- Legacy duplicate library IDs or playtime rows no longer make the merged
  startup snapshot throw; records are grouped deterministically.
- Automatic sign-in now always closes its loading state on failure and rebuilds
  the user-selection column instead of leaving the clock spinner forever.
- WebView2 disk/module caches are cleared before local frontend navigation so
  an in-place deployment cannot mix old imported modules with a new backend.
  Local storage, cookies, settings and user data are not cleared.
