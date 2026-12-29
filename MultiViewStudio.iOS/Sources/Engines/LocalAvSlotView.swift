import SwiftUI
import AVFoundation

/// Zero-dependency Apple AVPlayer + VideoToolbox slot view for HLS (.m3u8) & Local Video (.mp4 / .mov / .m4v).
struct LocalAvSlotView: UIViewRepresentable {
    let urlString: String
    let isLocalFile: Bool
    let isAudioActive: Bool
    let volumeGain: Int
    let loopEnabled: Bool
    let playbackSpeed: Double
    let isPaused: Bool
    let autoReconnectSec: Int
    let reloadToken: UUID?
    let onStatusChanged: (String, String, Bool) -> Void // (pill, stats, isAlert)

    func makeCoordinator() -> Coordinator {
        Coordinator(onStatusChanged: onStatusChanged)
    }

    func makeUIView(context: Context) -> PlayerContainerView {
        let view = PlayerContainerView()
        context.coordinator.container = view
        return view
    }

    func updateUIView(_ uiView: PlayerContainerView, context: Context) {
        let coord = context.coordinator
        coord.loopEnabled = loopEnabled
        coord.playbackSpeed = playbackSpeed
        coord.autoReconnectSec = autoReconnectSec

        if coord.lastUrl != urlString {
            coord.lastUrl = urlString
            coord.resetReconnect()
            coord.load(urlString: urlString, isLocal: isLocalFile, unmuted: isAudioActive, gain: volumeGain, paused: isPaused, speed: playbackSpeed)
        } else if let token = reloadToken, coord.lastReloadToken != token {
            coord.lastReloadToken = token
            coord.resetReconnect()
            coord.load(urlString: urlString, isLocal: isLocalFile, unmuted: isAudioActive, gain: volumeGain, paused: isPaused, speed: playbackSpeed)
        } else {
            coord.applyPlaybackState(unmuted: isAudioActive, gain: volumeGain, paused: isPaused, speed: playbackSpeed)
        }
    }

    static func dismantleUIView(_ uiView: PlayerContainerView, coordinator: Coordinator) {
        coordinator.stop()
    }

    final class PlayerContainerView: UIView {
        override class var layerClass: AnyClass { AVPlayerLayer.self }
        var playerLayer: AVPlayerLayer { layer as! AVPlayerLayer }

        override init(frame: CGRect) {
            super.init(frame: frame)
            backgroundColor = .black
            playerLayer.videoGravity = .resizeAspect
        }

        required init?(coder: NSCoder) { fatalError() }
    }

    final class Coordinator {
        private let maxReconnectAttempts = 10
        weak var container: PlayerContainerView?
        let onStatusChanged: (String, String, Bool) -> Void
        var lastUrl: String = ""
        var lastReloadToken: UUID?
        var loopEnabled: Bool = true
        var playbackSpeed: Double = 1.0
        var autoReconnectSec: Int = 3

        private var isLocalCurrent: Bool = false
        private var lastPaused: Bool = false
        private var lastUnmuted: Bool = false
        private var lastGain: Int = 100
        private var reconnectAttempts: Int = 0
        private var reconnectTimer: Timer?
        private var player: AVPlayer?
        private var endObserver: NSObjectProtocol?
        private var failObserver: NSObjectProtocol?
        private var stallObserver: NSObjectProtocol?
        private var statusObservation: NSKeyValueObservation?
        private var statsTimer: Timer?

        init(onStatusChanged: @escaping (String, String, Bool) -> Void) {
            self.onStatusChanged = onStatusChanged
        }

        func resetReconnect() {
            reconnectAttempts = 0
            reconnectTimer?.invalidate()
            reconnectTimer = nil
        }

        func load(urlString: String, isLocal: Bool, unmuted: Bool, gain: Int, paused: Bool, speed: Double) {
            stop()
            isLocalCurrent = isLocal
            lastPaused = paused
            lastUnmuted = unmuted
            lastGain = gain
            let trimmed = urlString.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else { return }

            let url: URL?
            if isLocal {
                url = LocalVideoPathHelper.resolveUrl(for: trimmed)
            } else {
                url = URL(string: trimmed) ?? trimmed.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed).flatMap { URL(string: $0) }
            }
            guard let mediaUrl = url else {
                onStatusChanged("⚠ ERR", "잘못된 주소", true)
                return
            }

            let item = AVPlayerItem(url: mediaUrl)
            let p = AVPlayer(playerItem: item)
            p.actionAtItemEnd = .none
            p.automaticallyWaitsToMinimizeStalling = false
            // Configure mute & volume BEFORE starting playback to eliminate audio blips
            p.isMuted = !unmuted
            p.volume = Float(min(1.0, max(0.0, Double(gain) / 100.0)))
            self.player = p
            container?.playerLayer.player = p

            endObserver = NotificationCenter.default.addObserver(
                forName: .AVPlayerItemDidPlayToEndTime,
                object: item,
                queue: .main
            ) { [weak self] _ in
                guard let self else { return }
                if self.isLocalCurrent && self.loopEnabled {
                    self.player?.seek(to: .zero)
                    self.player?.play()
                    self.player?.rate = Float(max(0.5, min(2.0, self.playbackSpeed)))
                } else if !self.isLocalCurrent {
                    self.scheduleReconnect()
                }
            }

            failObserver = NotificationCenter.default.addObserver(
                forName: .AVPlayerItemFailedToPlayToEndTime,
                object: item,
                queue: .main
            ) { [weak self] _ in
                self?.scheduleReconnect()
            }

            stallObserver = NotificationCenter.default.addObserver(
                forName: .AVPlayerItemPlaybackStalled,
                object: item,
                queue: .main
            ) { [weak self] _ in
                guard let self, !self.isLocalCurrent else { return }
                self.onStatusChanged("⚠ STALL", "HLS 버퍼링/지연...", true)
            }

            statusObservation = item.observe(\.status, options: [.new]) { [weak self] observed, _ in
                DispatchQueue.main.async {
                    guard let self else { return }
                    if observed.status == .failed {
                        self.scheduleReconnect()
                    } else if observed.status == .readyToPlay {
                        self.reconnectAttempts = 0
                    }
                }
            }

            statsTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
                self?.pollStats()
            }

            if !paused {
                p.play()
                if isLocal {
                    p.rate = Float(max(0.5, min(2.0, speed)))
                }
            }
        }

        func applyPlaybackState(unmuted: Bool, gain: Int, paused: Bool, speed: Double) {
            lastUnmuted = unmuted
            lastGain = gain
            guard let player else { return }
            player.isMuted = !unmuted
            player.volume = Float(min(1.0, max(0.0, Double(gain) / 100.0)))
            if paused != lastPaused {
                lastPaused = paused
                if paused {
                    player.pause()
                } else {
                    player.play()
                    if isLocalCurrent {
                        player.rate = Float(max(0.5, min(2.0, speed)))
                    }
                }
            } else if isLocalCurrent && !paused && player.timeControlStatus == .playing && abs(Double(player.rate) - speed) > 0.05 {
                player.rate = Float(max(0.5, min(2.0, speed)))
            }
        }

        private func scheduleReconnect() {
            guard !isLocalCurrent else {
                onStatusChanged("⚠ ERR", "로컬 영상 재생 오류", true)
                return
            }
            if autoReconnectSec <= 0 {
                onStatusChanged("⚠ OFFLINE", "HLS 연결 끊김", true)
                return
            }
            guard reconnectTimer == nil else { return }
            if reconnectAttempts >= maxReconnectAttempts {
                onStatusChanged("⚠ 재연결 실패", "최대 재시도 도달 — ↻ 터치", true)
                return
            }
            let mult = reconnectAttempts < 3 ? 1 : (reconnectAttempts < 6 ? 2 : 4)
            let delay = min(60.0, Double(max(1, autoReconnectSec) * mult))
            reconnectAttempts += 1
            onStatusChanged("⚠ RECONNECT #\(reconnectAttempts)/\(maxReconnectAttempts)", "HLS 재연결 (\(Int(delay))s)...", true)
            reconnectTimer = Timer.scheduledTimer(withTimeInterval: delay, repeats: false) { [weak self] _ in
                guard let self else { return }
                self.reconnectTimer = nil
                self.load(urlString: self.lastUrl, isLocal: false, unmuted: self.lastUnmuted, gain: self.lastGain, paused: false, speed: self.playbackSpeed)
            }
        }

        private func pollStats() {
            guard let item = player?.currentItem else { return }
            if item.status == .failed {
                scheduleReconnect()
                return
            }
            let sz = item.presentationSize
            let res = (sz.width > 0 && sz.height > 0) ? "\(Int(sz.width))x\(Int(sz.height))" : "AVPlayer"
            let mbps: String
            if let log = item.accessLog()?.events.last, log.observedBitrate > 0 {
                mbps = String(format: " | %.1f Mbps", log.observedBitrate / 1_000_000.0)
            } else {
                mbps = ""
            }
            let pill = isLocalCurrent ? (lastPaused ? "⏸ PAUSE" : "▶ PLAY") : "● HLS"
            onStatusChanged(pill, "VideoToolbox | \(res)\(mbps)", false)
        }

        func stop() {
            reconnectTimer?.invalidate()
            reconnectTimer = nil
            statsTimer?.invalidate()
            statsTimer = nil
            statusObservation?.invalidate()
            statusObservation = nil
            if let obs = endObserver { NotificationCenter.default.removeObserver(obs); endObserver = nil }
            if let obs = failObserver { NotificationCenter.default.removeObserver(obs); failObserver = nil }
            if let obs = stallObserver { NotificationCenter.default.removeObserver(obs); stallObserver = nil }
            player?.pause()
            player?.replaceCurrentItem(with: nil)
            player = nil
            container?.playerLayer.player = nil
        }
    }
}
