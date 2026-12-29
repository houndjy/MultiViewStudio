# MultiView Studio

> **AI-Generated Software Notice**: This application (architecture, source code, UI, and CI/CD workflows) was developed using AI (**Google Antigravity / Gemini**). Please review before deploying in mission-critical environments.

**MultiView Studio** is a standalone broadcast & livestream multiviewer for **Windows** and **macOS**, supporting up to **3×3 (9 channels)** of mixed web streams, low-latency network broadcast feeds (NDI / OMT / SRT / RTMP), and local video files in one unified grid.

*(한국어 설명은 아래 [한국어 안내](#한국어-안내-korean) 섹션에 있습니다.)*

## Key Features

### Multi-Source Input
* **Web Streaming Services**: YouTube, Twitch, SOOP, Kick, X (Twitter), and Facebook
  * In-slot navigation (blocks external popups and opens streams directly inside the slot)
  * One-click **Web UI Crop Mode** (`✂`) to isolate the video player and hide chat/chrome
  * Multiview hotkeys stay active even while focused inside an embedded web player (while preserving normal typing in search/chat fields)
* **Network Streams (NDI / OMT / SRT / RTMP)**:
  * **NDI (Dynamic Runtime)**: Automatic LAN discovery and low-bandwidth preview support via installed NDI Runtime (`Processing.NDI.Lib.x64.dll` loaded dynamically; no proprietary binaries bundled)
  * **OMT (Open Media Transport)**: Built-in LAN auto-discovery, sub-frame latency video rendering, multi-channel audio playback, and real-time stereo VU metering
  * **SRT & RTMP**: Hardware-accelerated decoding (`libmpv` on Windows; in-process `libmpv.2.dylib` + VideoToolbox on macOS with external `mpv` CLI fallback) with auto-reconnect and exact **SRT RTT, retransmission rate (%), and packet loss** telemetry
* **Local Video Playback**:
  * Watch-folder dropdown selector + drag-and-drop from file explorer
  * Play/Pause, seek bar, loop, **A–B segment loop**, **Auto-Next** playlist advance, and playback speed (`0.5x`–`2.0x`)

### Layout, UI & Workflow
* **3 Broadcast Layouts**: `2×2` (4 ch), `3×3` (9 ch), and **`2+5`** (2 large top feeds + 5 small ~16:9 bottom feeds)
* **Light & Dark Themes** + **Korean / English UI Switcher** + **Live Digital Clock, On-Air Timer & Fullscreen Floating HUD**
* **Monitoring, Alerts & Snapshots**:
  * Detailed stats overlay (`F9`): Codec, Resolution, FPS, Bitrate, Dropped Frames, plus SRT RTT / Retrans % / Packet Loss
  * **Full-Black Screen Detection & Snapshots (`F12`)**: Automatically logs exact wall-clock start/end timestamps and duration to daily log files (BT.709 studio-black aware), with instant PNG snapshot capture (`F12`, slot context menu) and optional **auto-snapshot on black screen**
  * **Silence Detection**: Highlights slot border red when audio stays at/below `-60 dB` for 1 second (configurable)
  * Automatic GitHub Releases update notification in the status bar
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
  * `POST /api/layout/{2x2|3x3|2+5}` — Switch grid layout
  * `POST /api/preset/load?name={PresetName}` — Load preset
  * `POST /api/sync` — Sync all live streams
  * `GET  /api/status` — Current multiview state (JSON)

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `1` – `9` / `Numpad 1`–`9` | Solo slot audio (press again to mute all) |
| `Shift + 1` – `9` | Multi-listen toggle |
| `Tab` | Maximize targeted (hovered/clicked) slot / restore multiview |
| `F9` | Toggle detailed stats overlay (Codec/Res/FPS/Bitrate/Drop/SRT) |
| `F10` | Toggle mouse hover/click lock |
| `F11` | Toggle true fullscreen mode (shows floating clock/timer/audio HUD when not in Clean View) |
| `F12` | Capture PNG snapshot of the multiview grid (or maximized slot) |
| `M` | Mute all channels |
| `H` | Toggle Clean View (hide slot headers) |
| `ESC` | Restore from maximized slot or fullscreen |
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
* **macOS Settings & Presets Storage / Reset**: User presets and settings persist across updates in `~/Library/Application Support/MultiViewStudio/` (`presets.json`, `settings.json`). To reset old presets back to factory defaults:
  ```bash
  rm -rf ~/Library/Application\ Support/MultiViewStudio/presets.json
  ```

### iPhone & iPad (`MultiViewStudio-iOS-Unsigned.ipa`) — Personal / Internal Sideload
* Native SwiftUI Universal iOS 16+ / iPadOS app with Web streaming (`WKWebView` + one-click Crop `✂`), **SRT / RTMP** (VideoToolbox via `MobileVLCKit`), **HLS**, **Local Video**, `2×2` / `3×3` / `2+5` / `1+2` layouts, Touch Lock, Live Clock & Timer, and **Desktop Preset JSON Import/Export**.
* Unsigned `.ipa` for personal/internal installation via **Sideloadly** (Windows/macOS) or **AltStore / SideStore** using your own Apple ID (or sign directly in Xcode on macOS).

---

## 한국어 안내 (Korean)

> **AI 제작 안내**: 이 프로그램(설계, 소스코드, UI, 자동 빌드 파이프라인)은 **AI(Google Antigravity / Gemini)**를 이용해 제작된 프로젝트입니다.

**MultiView Studio**는 **Windows**와 **macOS**에서 웹 스트리밍, 초저지연 네트워크 방송 피드(NDI / OMT / SRT / RTMP), 로컬 영상 파일을 최대 **3×3(9채널)** 한 화면에서 통합 모니터링할 수 있는 독립 실행형 방송 멀티뷰 프로그램입니다.

### 주요 기능
* **다중 소스 통합 지원**
  * **웹 스트리밍**: YouTube, Twitch, SOOP, Kick, X(Twitter), Facebook — 외부 팝업 차단(슬롯 내 즉시 열기), 원클릭 **웹 UI 크롭(`✂`)**, 웹 플레이어 포커스 중에도 단축키 정상 동작
  * **네트워크 스트림 (NDI / OMT / SRT / RTMP)**:
    * **NDI (동적 런타임)**: PC에 설치된 NDI Runtime(`Processing.NDI.Lib.x64.dll`)을 자동 감지하여 LAN 자동 탐색 및 저대역폭 프리뷰 지원 (독점 바이너리 미포함)
    * **OMT (Open Media Transport)**: LAN 자동 탐색 및 초저지연 수신, 멀티채널 오디오 및 실시간 스테레오 VU 미터
    * **SRT / RTMP**: 하드웨어 가속 재생, 자동 재접속(재시도 횟수 표시), **정확한 SRT RTT(ms)·재전송률(%)·패킷 손실** 실시간 통계 표시
  * **로컬 영상 파일**: 감시 폴더 드롭다운 선택 + 탐색기 드래그 앤 드롭, 재생/일시정지, 탐색 슬라이더, 반복(Loop), **A–B 구간 반복**, **자동 다음 곡(Auto-Next)**, 배속(`0.5x`~`2.0x`)
* **레이아웃, 테마, 모니터링 & 알림**
  * **`2×2`** (4채널), **`3×3`** (9채널), **`2+5`** (상단 빅 2개 + 하단 스몰 5개, 7채널)
  * **Light / Dark 모드** + **한국어 / English UI 전환** + **실시간 디지털 시계 · 클릭형 On-Air 경과 타이머 · 전체화면 플로팅 HUD**
  * **상세 통계 오버레이(`F9`)**: 코덱 / 해상도 / 프레임레이트(FPS) / 비트레이트 / 드롭 프레임 + SRT RTT·재전송률·패킷 손실
  * **전체 블랙 감지 · 로그 & 스냅샷(`F12`)**: BT.709 스튜디오 블랙까지 감지하여 실제 시각(시작/종료/지속시간)을 일별 로그에 기록, `F12`·슬롯 우클릭 PNG 스냅샷 및 블랙 감지 시 자동 스냅샷 저장 지원
  * **무음 경고**: 1초간 `-60 dB` 이하(설정 가능) 시 슬롯 테두리만 붉게 강조 표시
  * **마우스 오버/클릭 잠금(`F10`)** 및 **진정한 전체화면(`F11`)**, macOS `libmpv.2.dylib` 슬롯 내장 재생, GitHub Releases 자동 업데이트 알림
  * 슬롯 헤더(`CH 1`~`CH 9` 기본)에서 **이름·주소 클릭 인라인 편집**, 뒤로가기(`◀`), 슬롯 절전(`⏸`), 라이브 동기화(`↻`), 드래그 앤 드롭 슬롯 스왑, 프리셋 관리(추가/복제/삭제/JSON 내보내기·불러오기)
* **오디오 제어 & 외부 연동**
  * 숫자키 `1`~`9`(넘패드 포함) 오디오 솔로, 같은 키 재입력 시 전체 음소거, `Shift + 1~9` 멀티 청취, `Tab` 타겟 슬롯 전체 확대/복귀
  * 전역 단축키(`Alt + 1~9`, `Alt + 0`), 슬롯별 볼륨 보정(`0`~`200%`), 출력 장치 선택, 실시간 스테레오 VU 미터
  * Stream Deck / Companion 연동용 로컬 **HTTP 제어 API** (기본값 꺼짐, `localhost` 전용 바인딩 및 선택적 API 키 인증 지원)

### 개인정보 및 보안
* 본 프로그램은 사용자의 계정 아이디·비밀번호를 읽거나 수집·전송하지 않으며, 로그인은 내장 브라우저 엔진이 자체 처리합니다.
* 비밀번호 자동저장·자동완성·개발자 도구는 기본 비활성화되어 있으며, 로그인 세션은 포터블 프리셋 폴더와 격리되어 보관됩니다.
* 설정 창에서 **시크릿(InPrivate) 모드**, **종료 시 자동 로그아웃**, **원클릭 전체 로그인·쿠키 삭제**를 사용할 수 있습니다.
* 공용 방송실 PC에서는 모니터링 전용 계정을 사용하시고, 반드시 공식 [GitHub Releases](https://github.com/houndjy/MultiViewStudio/releases)의 파일(`SHA256SUMS.txt` 검증 가능)을 이용해 주세요.

### 다운로드 및 실행 방법
* **Windows**: `MultiViewStudio.exe` 단일 파일 다운로드 후 바로 실행 (별도 설치 불필요, 최초 1회 실행 시 내장 런타임 자동 준비)
* **macOS**: 본인 Mac 기종에 맞는 `.zip`(Apple Silicon / Intel) 압축 해제 후, 최초 1회 터미널에서 아래 명령어 실행:
  ```bash
  xattr -cr MultiViewStudio.app
  ```
  *(SRT/RTMP 재생 시 `brew install mpv` 추가 설치 권장)*
  * **macOS 설정·프리셋 저장 경로 및 초기화**: 이전 버전의 프리셋·설정은 업데이트 후에도 `~/Library/Application Support/MultiViewStudio/` (`presets.json`, `settings.json`)에 유지됩니다. 기본 프리셋으로 초기화하려면 앱 종료 후 아래 명령어를 실행하세요:
    ```bash
    rm -rf ~/Library/Application\ Support/MultiViewStudio/presets.json
    ```
* **iPhone / iPad (`MultiViewStudio-iOS-Unsigned.ipa`, 개인·내부용)**: Windows/macOS에서 **Sideloadly** 또는 **AltStore / SideStore**에 본인 Apple ID로 서명하여 설치할 수 있습니다. *(유튜브·트위치·SOOP 웹 크롭, SRT/RTMP VideoToolbox, HLS, 로컬 영상, 데스크톱 프리셋 JSON 가져오기 지원)*
