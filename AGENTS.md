# AllyShell build and publish rules

- Publish only a clean self-contained `win-x64` Release build to `artifacts/AllyShell-win-x64/`.
- Do not create delta updates, manifests, build-ID snapshots, delete lists, or incremental publish folders.
- Never include user settings, API keys, artwork, personal data, or runtime data in publish output.
- Never automatically connect to or deploy to a ROG Ally.
- Do not alter application behavior, user navigation, playback behavior, or existing runtime features as part of publishing work.
