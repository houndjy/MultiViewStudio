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
    let reloadToken: UUID?
    let onStatsUpdated: (String) -> Void

    func makeCoordinator() -> Coordinator {
        Coordinator(onStatsUpdated: onStatsUpdated)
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

        if coord.lastUrl != urlString {
            coord.lastUrl = urlString
            coord.load(urlString: urlString, isLocal: isLocalFile)
        } else if let token = reloadToken, coord.lastReloadToken != token {
            coord.lastReloadToken = token
            coord.load(urlString: urlString, isLocal: isLocalFile)
        }

        coord.applyPlaybackState(unmuted: isAudioActive, gain: volumeGain, paused: isPaused, speed: playbackSpeed)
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
        weak var container: PlayerContainerView?
        let onStatsUpdated: (String) -> Void
        var lastUrl: String = ""
        var lastReloadToken: UUID?
        var loopEnabled: Bool = true
        var playbackSpeed: Double = 1.0

        private var player: AVPlayer?
        private var endObserver: NSObjectProtocol?
        private var statsTimer: Timer?

        init(onStatsUpdated: @escaping (String) -> Void) {
            self.onStatsUpdated = onStatsUpdated
        }

        func load(urlString: String, isLocal: Bool) {
            stop()
            let trimmed = urlString.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else { return }

            let url: URL?
            if isLocal {
                url = trimmed.hasPrefix("file://") ? URL(string: trimmed) : URL(fileURLWithPath: trimmed)
            } else {
                url = URL(string: trimmed)
            }
            guard let mediaUrl = url else { return }

            let item = AVPlayerItem(url: mediaUrl)
            let p = AVPlayer(playerItem: item)
            p.actionAtItemEnd = .none
            p.automaticallyWaitsToMinimizeStalling = false
            self.player = p
            container?.playerLayer.player = p

            endObserver = NotificationCenter.default.addObserver(
                forName: .AVPlayerItemDidPlayToEndTime,
                object: item,
                queue: .main
            ) { [weak self] _ in
                guard let self, self.loopEnabled else { return }
                self.player?.seek(to: .zero)
                self.player?.play()
                self.player?.rate = Float(self.playbackSpeed)
            }

            statsTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
                self?.pollStats()
            }

            p.play()
        }

        func applyPlaybackState(unmuted: Bool, gain: Int, paused: Bool, speed: Double) {
            guard let player else { return }
            player.isMuted = !unmuted
            player.volume = Float(min(1.0, max(0.0, Double(gain) / 100.0)))
            if paused {
                player.pause()
            } else if player.timeControlStatus != .playing {
                player.play()
                player.rate = Float(max(0.5, min(2.0, speed)))
            } else if abs(Double(player.rate) - speed) > 0.05 {
                player.rate = Float(max(0.5, min(2.0, speed)))
            }
        }

        private func pollStats() {
            guard let item = player?.currentItem else { return }
            let sz = item.presentationSize
            let res = (sz.width > 0 && sz.height > 0) ? "\(Int(sz.width))x\(Int(sz.height))" : "AVPlayer"
            let mbps: String
            if let log = item.accessLog()?.events.last, log.observedBitrate > 0 {
                mbps = String(format: " | %.1f Mbps", log.observedBitrate / 1_000_000.0)
            } else {
                mbps = ""
            }
            onStatsUpdated("VideoToolbox | \(res)\(mbps)")
        }

        func stop() {
            statsTimer?.invalidate()
            statsTimer = nil
            if let obs = endObserver {
                NotificationCenter.default.removeObserver(obs)
                endObserver = nil
            }
            player?.pause()
            player?.replaceCurrentItem(with: nil)
            player = nil
            container?.playerLayer.player = nil
        }
    }
}
