import SwiftUI
import CryptoKit
#if canImport(MobileVLCKit)
import MobileVLCKit
#endif

/// Hardware-accelerated (VideoToolbox) SRT / RTMP / RTSP / MKV / TS receiver powered by official MobileVLCKit.
/// Passes SRT passphrase, streamid, and latency via in-memory VLCMedia options (never exposed on CLI or logs).
struct VlcSlotView: UIViewRepresentable {
    let config: SlotConfig
    let isAudioActive: Bool
    let autoReconnectSec: Int
    let isPaused: Bool
    let reloadToken: UUID?
    let onStatusChanged: (String, String, Bool) -> Void // (pill, stats, isAlert)

    func makeCoordinator() -> Coordinator {
        Coordinator(onStatusChanged: onStatusChanged)
    }

    func makeUIView(context: Context) -> UIView {
        let view = UIView(frame: .zero)
        view.backgroundColor = .black
        view.clipsToBounds = true
        context.coordinator.attachView(view)
        return view
    }

    func updateUIView(_ uiView: UIView, context: Context) {
        let coord = context.coordinator
        coord.autoReconnectSec = autoReconnectSec
        coord.localLoop = config.localLoop
        coord.applyAudio(unmuted: isAudioActive, gain: config.volumeGain)

        let passHash = Self.hashPassphrase(config.srtPassphrase)
        let sig = "\(config.kind.rawValue)|\(config.url)|\(config.srtLatencyMs)|\(config.srtStreamId)|\(passHash)"
        if coord.lastSignature != sig {
            coord.lastSignature = sig
            coord.resetReconnect()
            coord.startStream(config: config)
        } else if let token = reloadToken, coord.lastReloadToken != token {
            coord.lastReloadToken = token
            coord.resetReconnect()
            coord.startStream(config: config)
        }

        if config.kind == .local {
            coord.applyLocalPlayback(paused: isPaused, speed: config.localSpeed)
        }
    }

    private static func hashPassphrase(_ pass: String) -> String {
        guard !pass.isEmpty else { return "0" }
        let digest = SHA256.hash(data: Data(pass.utf8))
        return digest.prefix(8).map { String(format: "%02x", $0) }.joined()
    }

    static func dismantleUIView(_ uiView: UIView, coordinator: Coordinator) {
        coordinator.stopAndRelease()
    }

    final class Coordinator: NSObject {
        private let maxReconnectAttempts = 10
        let onStatusChanged: (String, String, Bool) -> Void
        var lastSignature: String = ""
        var lastReloadToken: UUID?
        var autoReconnectSec: Int = 3
        var localLoop: Bool = true
        private var lastPaused: Bool = false

        private var currentConfig: SlotConfig?
        private var reconnectAttempts = 0
        private var reconnectTimer: Timer?
        private var statsTimer: Timer?
        private var streamStartDate = Date.distantPast
        private var isMuted = true
        private var volumeGain = 100

        #if canImport(MobileVLCKit)
        private var player: VLCMediaPlayer?
        private weak var drawableView: UIView?
        #endif

        init(onStatusChanged: @escaping (String, String, Bool) -> Void) {
            self.onStatusChanged = onStatusChanged
        }

        func attachView(_ view: UIView) {
            #if canImport(MobileVLCKit)
            self.drawableView = view
            let p = VLCMediaPlayer()
            p.drawable = view
            p.delegate = self
            self.player = p
            #endif
        }

        func resetReconnect() {
            reconnectAttempts = 0
            reconnectTimer?.invalidate()
            reconnectTimer = nil
        }

        func applyAudio(unmuted: Bool, gain: Int) {
            isMuted = !unmuted
            volumeGain = min(200, max(0, gain))
            #if canImport(MobileVLCKit)
            player?.audio?.isMuted = isMuted
            player?.audio?.volume = Int32(volumeGain)
            #endif
        }

        func applyLocalPlayback(paused: Bool, speed: Double) {
            #if canImport(MobileVLCKit)
            guard let player else { return }
            if paused != lastPaused {
                lastPaused = paused
                if paused { player.pause() } else { player.play() }
            }
            let targetRate = Float(max(0.5, min(2.0, speed)))
            if abs(player.rate - targetRate) > 0.05 && !paused {
                player.rate = targetRate
            }
            #endif
        }

        func startStream(config: SlotConfig) {
            currentConfig = config
            lastPaused = false
            reconnectTimer?.invalidate()
            statsTimer?.invalidate()

            #if canImport(MobileVLCKit)
            guard let player else { return }
            player.stop()

            var trimmed = config.url.trimmingCharacters(in: .whitespacesAndNewlines)
            if config.kind == .srt && !trimmed.isEmpty && !trimmed.contains("://") {
                trimmed = "srt://" + trimmed
            }
            let mediaUrl: URL?
            if config.kind == .local {
                mediaUrl = LocalVideoPathHelper.resolveUrl(for: trimmed)
            } else {
                mediaUrl = URL(string: trimmed)
            }
            guard !trimmed.isEmpty, let mediaUrl else {
                onStatusChanged("IDLE", "주소 미지정", false)
                return
            }

            let media = VLCMedia(url: mediaUrl)
            let cacheMs = max(120, config.srtLatencyMs)
            var options: [String: Any] = [
                "network-caching": cacheMs,
                "live-caching": cacheMs
            ]

            if config.kind == .srt {
                if config.srtLatencyMs > 0 {
                    options["srt-latency"] = config.srtLatencyMs
                }
                if !config.srtStreamId.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                    options["srt-streamid"] = config.srtStreamId.trimmingCharacters(in: .whitespacesAndNewlines)
                }
                if !config.srtPassphrase.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                    // Passed in-memory to libvlc/libsrt module (never via CLI or logged)
                    options["srt-passphrase"] = config.srtPassphrase.trimmingCharacters(in: .whitespacesAndNewlines)
                }
            }

            media.addOptions(options)
            player.media = media
            applyAudio(unmuted: !isMuted, gain: volumeGain)
            streamStartDate = Date()
            player.play()

            let encPrefix = (config.kind == .srt && !config.srtPassphrase.isEmpty) ? "🔒 " : ""
            onStatusChanged(config.platformLabel, "\(encPrefix)연결 중...", false)

            statsTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
                self?.pollStats()
            }
            #else
            onStatusChanged("VLC", "MobileVLCKit 미포함 빌드 (HLS/Web 사용 가능)", true)
            #endif
        }

        private func pollStats() {
            #if canImport(MobileVLCKit)
            guard let player, let cfg = currentConfig else { return }
            let state = player.state
            if state == .playing {
                reconnectAttempts = 0
                // Re-enforce mute/volume after MobileVLCKit initializes audio output
                player.audio?.isMuted = isMuted
                player.audio?.volume = Int32(volumeGain)
                if cfg.kind == .local {
                    let targetRate = Float(max(0.5, min(2.0, cfg.localSpeed)))
                    if !lastPaused && abs(player.rate - targetRate) > 0.05 {
                        player.rate = targetRate
                    }
                }
                let size = player.videoSize
                let stats = player.media?.statistics
                // LibVLC f_demux_bitrate * 8000 = kb/s -> * 8.0 = Mbps
                let mbps = Double(stats?.demuxBitrate ?? 0) * 8.0
                let lost = stats?.lostPictures ?? 0
                let encTag = (cfg.kind == .srt && !cfg.srtPassphrase.isEmpty) ? "🔒 " : ""
                let resStr = (size.width > 0 && size.height > 0) ? "\(Int(size.width))x\(Int(size.height))" : "VideoToolbox"
                let text = String(format: "%@%@ | %.1f Mbps | Drop %d", encTag, resStr, max(0, mbps), lost)
                onStatusChanged("● LIVE", text, false)
            } else if cfg.kind == .local && state == .ended && localLoop {
                startStream(config: cfg)
            } else if cfg.kind != .local && (state == .error || state == .ended || (state == .stopped && Date().timeIntervalSince(streamStartDate) > 5.0)) {
                scheduleReconnect()
            }
            #endif
        }

        private func scheduleReconnect() {
            guard let cfg = currentConfig else { return }
            if autoReconnectSec <= 0 {
                onStatusChanged("⚠ OFFLINE", "연결 끊김 — ↻ 터치로 재연결", true)
                return
            }
            guard reconnectTimer == nil else { return }
            if reconnectAttempts >= maxReconnectAttempts {
                onStatusChanged("⚠ 재연결 실패", "최대 재시도 도달 — ↻ 터치로 재연결", true)
                return
            }
            let mult = reconnectAttempts < 3 ? 1 : (reconnectAttempts < 6 ? 2 : 4)
            let delay = min(60.0, Double(max(1, autoReconnectSec) * mult))
            reconnectAttempts += 1
            onStatusChanged("⚠ RECONNECT #\(reconnectAttempts)/\(maxReconnectAttempts)", "재연결 대기 (\(Int(delay))s)...", true)
            reconnectTimer = Timer.scheduledTimer(withTimeInterval: delay, repeats: false) { [weak self] _ in
                self?.reconnectTimer = nil
                self?.startStream(config: cfg)
            }
        }

        func stopAndRelease() {
            reconnectTimer?.invalidate()
            reconnectTimer = nil
            statsTimer?.invalidate()
            statsTimer = nil
            #if canImport(MobileVLCKit)
            player?.delegate = nil
            player?.stop()
            player?.media = nil
            player = nil
            #endif
        }
    }
}

#if canImport(MobileVLCKit)
extension VlcSlotView.Coordinator: VLCMediaPlayerDelegate {
    func mediaPlayerStateChanged(_ aNotification: Notification) {
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.pollStats()
        }
    }
}
#endif
