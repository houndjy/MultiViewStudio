# MultiView Studio

**MultiView Studio** is a standalone broadcast & livestream multiviewer for **Windows** and **macOS**, supporting up to **3×3 (9 channels)** of mixed web streams, low-latency private broadcast feeds, and local video files in a single unified monitoring grid.

## Key Features

### Multi-Source Input
* **Web Streaming Services**: YouTube, Twitch, SOOP, Kick, X (Twitter), and Facebook
  * Shared browser session for persistent logins (protected by Windows DPAPI; password autosave disabled)
  * One-click **Web UI Crop Mode** (`✂`) to isolate the `<video>` element and hide chat/chrome
  * Automatic popup interception (opens stream links directly inside the slot instead of external popups)
  * Capture-phase shortcut interception so multiview hotkeys work even while focused inside a web player
  * One-click **Clear All Web Sessions / Cookies** in Settings for shared control-room PCs
* **Private & Broadcast Protocols**:
  * **OMT (Open Media Transport)**: Built-in LAN DNS-SD auto-discovery (`libomtnet` + `libvmx`), sub-frame latency BGRA rendering, 32-bit float audio output, and real-time stereo VU metering
  * **SRT & RTMP**: Hardware-accelerated decoding (`libmpv` with NVDEC / D3D11VA / QSV on Windows; `mpv` / VideoToolbox on macOS), SRT Latency / Stream ID / DPAPI-encrypted Passphrase support
* **Local Video Playback**:
  * Watch-folder dropdown selector + drag-and-drop from file explorer
  * Play/Pause, seek bar, loop toggle, and playback speed (`0.5x`–`2.0x`)

### Layout, UI & Workflow
* **3 Broadcast Layouts**: `2×2` (4 ch), `3×3` (9 ch), and **`2+4`** (2 large top feeds + 4 small bottom feeds)
* **Light & Dark Themes**: Instant theme switching for control rooms or bright offices
* **Per-Slot Controls**:
  * Clickable inline **custom label** and **URL bar** (hotkeys automatically pause while typing)
  * Web back button (`◀`), per-slot **Sleep/Pause** (`⏸`) to save CPU/GPU, Live Sync (`↻`), Source Picker (`⚙`), and Maximize (`⛶`)
  * Drag slot headers to **swap positions**; double-click or press `Tab` to maximize/restore
* **Presets & Multi-Monitor**:
  * Preset Manager (Add, Duplicate, Rename, Delete, JSON Export/Import)
  * Multi-window support (`+ Window`) for secondary monitors, Always-on-Top pin, Clean View, and Stats Overlay

### Audio Monitoring & External Control
* **Instant Keyboard Audio Switching**:
  * `1`–`9` / `Numpad 1`–`9`: Solo audio for slot `1`–`9` (press active key again to mute all)
  * `Shift + 1`–`9`: Multi-listen (monitor multiple channels simultaneously)
  * `Alt + 1`–`9` / `Alt + 0`: System-wide global hotkeys (Windows)
  * Per-slot Gain Trim (`0`–`200%`), Windows WASAPI output device selector, loudness normalization, and real-time stereo VU meters
* **Stability & Alerts**: Auto-reconnect, stream freeze detection, silence threshold warning, and live CPU/RAM/Network monitor
* **HTTP Control API** (Stream Deck / Bitfocus Companion ready on `http://127.0.0.1:8090`):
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

## Download & Quick Start

Download the latest binaries from the [Releases](https://github.com/houndjy/MultiViewStudio/releases) page:

### Windows (`MultiViewStudio.exe`)
* **100% Standalone Single-File Executable** — bundles .NET 8 WPF, WebView2 Fixed Version Runtime, `libmpv`, and OMT (`libomtnet` / `libvmx`). No installers or external codecs required.
* On first launch, the bundled WebView2 runtime extracts automatically into `MultiViewStudio_Data` beside the executable (~15–25s once). Subsequent launches start immediately.

### macOS (`MultiViewStudio-macOS-AppleSilicon.zip` / `MultiViewStudio-macOS-Intel.zip`)
* Built natively on macOS with `WKWebView` + bundled OMT (`libomtnet` / `libvmx.dylib` / `libomt.dylib`) and Ad-hoc code signing.
* Unzip and remove quarantine once in Terminal before opening:
  ```bash
  xattr -cr MultiViewStudio.app
  ```
* Optional for SRT/RTMP playback with Apple VideoToolbox acceleration:
  ```bash
  brew install mpv
  ```

## Building from Source

### Windows (.NET 8 SDK)
```powershell
dotnet publish MultiViewStudio.csproj -c Release -r win-x64 -o dist
```

### macOS (.NET 8 SDK)
```bash
dotnet publish MultiViewStudio.Mac/MultiViewStudio.Mac.csproj -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o dist_mac
```
