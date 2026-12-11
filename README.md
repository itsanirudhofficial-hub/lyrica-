# Lyrica — Built-in YouTube Music Player & Synced Lyrics

A standalone Windows desktop **YouTube Music Premium player + Apple Music–style lyrics + Viral Kinetic Stage + Always-on-Top Floating Overlay** — **no external browser required**.

## Quick Start

1. Build & launch:
   ```bat
   launch.bat
   ```
   Or build directly:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
   Start-Process .\bin\YtmLyrics.exe --open
   ```
2. Click **Sign In** in the top bar (or inside the embedded YouTube Music player) to sign into your **YouTube Music Premium** account once. Your session stays saved locally (`data/webview2-profile`).
3. Switch views anytime from the top bar:
   - **Split View** — Browse & play YouTube Music on the left, live synced lyrics on the right
   - **YouTube Music** — Full-width built-in player
   - **Full Lyrics** — Apple Music–style blurred artwork + synced lyrics
   - **Kinetic ⚡** — Viral OLED glowing-border word-by-word kinetic typography screensaver (`F11` for true fullscreen)

## Optional Browser Extension (Millisecond-Accurate Sync)

For ultra-tight timing and instant lyric-click seeking directly inside `music.youtube.com`:

1. Open `chrome://extensions` or `edge://extensions`.
2. Turn on **Developer mode**.
3. Click **Load unpacked** and select the `extension` folder inside this repository.
4. Open or refresh `https://music.youtube.com` — the status pill in the Full App switches to **Extension · Live**.

## Shortcuts & Controls

- **`Ctrl + Alt + Y`** — Toggle Floating Mini Overlay
- **`Ctrl + Alt + L`** — Toggle Click-Through Lock mode on Floating Overlay
- **`Ctrl + Alt + O`** — Open Full Lyrics App
- **`Ctrl + Alt + K`** — Launch Viral Kinetic Screensaver Stage
- **In Full Lyrics App**:
  - `K` — Toggle Viral Kinetic Stage (OLED Edge-Glow + Word-by-Word Pop Typography)
  - `Space` — Play / Pause
  - `Left` / `Right` — Seek ±5s (or click any lyric line to jump straight to it)
  - `Up` / `Down` — Nudge lyric timing offset ±100ms
  - `F` — Focus / Fullscreen Mode
  - `O` — Toggle Floating Mini Overlay
