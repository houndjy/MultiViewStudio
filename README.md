# MultiView Studio

**MultiView Studio** is a standalone broadcast & livestream multiviewer for **Windows** and **macOS**, supporting up to **3×3 (9 channels)** of mixed web streams, low-latency private broadcast feeds, and local video files in one unified grid.

## Key Features

### Multi-Source Input
* **Web Streaming Services**: YouTube, Twitch, SOOP, Kick, X (Twitter), and Facebook
  * In-slot navigation (blocks external popups and opens streams directly inside the slot)
  * One-click **Web UI Crop Mode** (`✂`) to isolate the video player and hide chat/chrome
  * Multiview hotkeys stay active even while focused inside an embedded web player (while preserving normal typing in search/chat fields)
* **Private & Broadcast Protocols**:
  * **OMT (Open Media Transport)**: Built-in LAN auto-discovery, sub-frame latency video rendering, multi-channel audio playback, and real-time stereo VU metering
  * **SRT & RTMP**: Hardware-accelerated decoding (`libmpv` on Windows; `mpv` / VideoToolbox on macOS) with configurable latency, Stream ID, and passphrase support
* **Local Video Playback**:
  * Watch-folder dropdown selector + drag-and-drop from file explorer
  * Play/Pause, seek bar, loop toggle, and playback speed (`0.5x`–`2.0x`)

### Layout, UI & Workflow
* **3 Broadcast Layouts**: `2×2` (4 ch), `3×3` (9 ch), and **`2+4`** (2 large top feeds + 4 small bottom feeds)
* **Light & Dark Themes**: Instant switching between control-room Dark mode and office Light mode
* **Per-Slot Controls**:
  * Clickable inline **custom label** and **URL bar**
  * Web back button (`◀`), per-slot **Sleep/Pause** (`⏸`) to save CPU/GPU, Live Sync (`↻`), Source Picker (`⚙`), and Maximize (`⛶`)
  * Drag slot headers to swap positions; double-click or press `Tab` to maximize/restore
* **Presets & Multi-Monitor**:
  * Preset Manager (Add, Duplicate, Rename, Delete, JSON Export/Import)
  * Multi-window support (`+ Window`) for secondary monitors, Always-on-Top pin, Clean View, and Stats Overlay

### Audio Monitoring & External Control
* **Instant Keyboard Audio Switching**:
  * `1`–`9` / `Numpad 1`–`9`: Solo channel audio (press active key again to mute all)
  * `Shift + 1`–`9`: Multi-listen (monitor multiple channels simultaneously)
  * `Alt + 1`–`9` / `Alt + 0`: System-wide global audio hotkeys (Windows)
  * Per-slot Gain Trim (`0`–`200%`), audio output device selection, loudness normalization, and real-time stereo VU meters
* **Stability & Alerts**: Auto-reconnect, stream freeze detection, silence threshold warning, and live CPU/RAM/Network monitor
* **Local HTTP Control API** (Stream Deck / Bitfocus Companion ready; optional API key authentication):
  * `POST /api/audio/solo/{1-9}` — Solo channel audio
  * `POST /api/audio/toggle/{1-9}` — Toggle multi-listen channel
  * `POST /api/audio/mute` — Mute all channels
  * `POST /api/layout/{2x2|3x3|2+4}` — Switch grid layout
  * `POST /api/preset/load?name={PresetName}` — Load preset
  * `POST /api/sync` — Sync all live streams
  * `GET  /api/status` — Current multiview state (JSON)

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `1` – `9` / `Numpad 1`–`9` | Solo slot audio (press again to mute all) |
| `Shift + 1` – `9` | Multi-listen toggle |
| `Tab` | Maximize targeted (hovered/clicked) slot / restore multiview |
| `M` | Mute all channels |
| `H` | Toggle Clean View (hide slot headers) |
| `F11` | Toggle Fullscreen |
| `ESC` | Restore from maximized slot |
| `Alt + 1`–`9` / `Alt + 0` | Global hotkeys when another app is focused (Windows) |

## Privacy & Security
* **No Credential Collection**: MultiView Studio does not read, log, or transmit your account credentials. Sign-ins are handled solely by the embedded browser engine.
* **Session Controls & Isolation**: Browser password autosave and autofill are disabled by default, web sessions are isolated from portable preset folders, and optional **InPrivate mode** / **Clear Sessions on Exit** / one-click **Clear All Web Sessions** are available in Settings.
* **Safe Preset Sharing**: Sensitive stream passphrases are automatically stripped when exporting presets to JSON.
* **Recommended Practice**: On shared production machines, use a dedicated monitoring account and download binaries only from official [GitHub Releases](https://github.com/houndjy/MultiViewStudio/releases) (verifiable via `SHA256SUMS.txt`).

## Download & Quick Start

Download the latest release from [GitHub Releases](https://github.com/houndjy/MultiViewStudio/releases):

### Windows (`MultiViewStudio.exe`)
* **Standalone Single-File Executable** — no installers or external codec packs required.
* On first launch, the bundled browser runtime prepares automatically (~15–25s once); subsequent launches start immediately.

### macOS (`MultiViewStudio-macOS-AppleSilicon.zip` / `MultiViewStudio-macOS-Intel.zip`)
* Self-contained `.app` bundle built on macOS with `WKWebView` and bundled OMT libraries.
* Unzip and clear macOS quarantine once in Terminal before opening:
  ```bash
  xattr -cr MultiViewStudio.app
  ```
* Optional for SRT/RTMP playback with Apple VideoToolbox acceleration:
  ```bash
  brew install mpv
  ```

## Building from Source

```powershell
# Windows (.NET 8 SDK)
dotnet publish MultiViewStudio.csproj -c Release -r win-x64 -o dist

# macOS (.NET 8 SDK)
dotnet publish MultiViewStudio.Mac/MultiViewStudio.Mac.csproj -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o dist_mac
```
