import SwiftUI
import UniformTypeIdentifiers

struct SourcePickerSheet: View {
    @EnvironmentObject var store: PresetStore
    @Environment(\.dismiss) private var dismiss

    let slotIndex: Int
    let onApply: (SlotConfig) -> Void

    @State private var tab: Int = 0 // 0=Web, 1=Network, 2=Local
    @State private var name: String = ""
    @State private var volumeGain: Double = 100

    // Web
    @State private var webPlatform: String = "YouTube"
    @State private var webUrl: String = ""
    @State private var webCrop: Bool = false
    @State private var desktopUA: Bool = true

    // Network
    @State private var netKind: SourceKind = .srt
    @State private var netUrl: String = ""
    @State private var srtLatency: String = "120"
    @State private var srtStreamId: String = ""
    @State private var srtPassphrase: String = ""

    // Local
    @State private var localPath: String = ""
    @State private var localLoop: Bool = true
    @State private var localSpeed: Double = 1.0
    @State private var showFileImporter: Bool = false
    @State private var isCopyingFile: Bool = false
    @State private var copyErrorMessage: String = ""

    init(slotIndex: Int, initialConfig: SlotConfig, onApply: @escaping (SlotConfig) -> Void) {
        self.slotIndex = slotIndex
        self.onApply = onApply
        _name = State(initialValue: initialConfig.name)
        _volumeGain = State(initialValue: Double(initialConfig.volumeGain))
        _webPlatform = State(initialValue: initialConfig.kind == .web ? initialConfig.platformLabel : "YouTube")
        _webUrl = State(initialValue: initialConfig.kind == .web ? initialConfig.url : "")
        _webCrop = State(initialValue: initialConfig.webCropEnabled)
        _desktopUA = State(initialValue: initialConfig.useDesktopUserAgent)
        _netKind = State(initialValue: [.srt, .rtmp, .hls].contains(initialConfig.kind) ? initialConfig.kind : .srt)
        _netUrl = State(initialValue: [.srt, .rtmp, .hls].contains(initialConfig.kind) ? initialConfig.url : "")
        _srtLatency = State(initialValue: "\(initialConfig.srtLatencyMs)")
        _srtStreamId = State(initialValue: initialConfig.srtStreamId)
        _srtPassphrase = State(initialValue: initialConfig.srtPassphrase)
        _localPath = State(initialValue: initialConfig.kind == .local ? initialConfig.url : "")
        _localLoop = State(initialValue: initialConfig.localLoop)
        _localSpeed = State(initialValue: initialConfig.localSpeed)

        switch initialConfig.kind {
        case .srt, .rtmp, .hls: _tab = State(initialValue: 1)
        case .local: _tab = State(initialValue: 2)
        default: _tab = State(initialValue: 0)
        }
    }

    var body: some View {
        NavigationStack {
            Form {
                Section(store.t("공통 설정", "General")) {
                    TextField(store.t("표시 이름 (예: CH 1)", "Label (e.g. CH 1)"), text: $name)
                    VStack(alignment: .leading) {
                        HStack {
                            Text(store.t("볼륨 보정 (Gain)", "Volume Gain"))
                            Spacer()
                            Text("\(Int(volumeGain))%")
                                .font(.system(.body, design: .monospaced))
                                .foregroundColor(.accentColor)
                        }
                        Slider(value: $volumeGain, in: 0...200, step: 5)
                    }
                }

                Section {
                    Picker(store.t("소스 유형", "Source Type"), selection: $tab) {
                        Text(store.t("웹 스트리밍", "Web")).tag(0)
                        Text(store.t("네트워크 (SRT/RTMP/HLS)", "Network")).tag(1)
                        Text(store.t("로컬 영상", "Local")).tag(2)
                    }
                    .pickerStyle(.segmented)
                }

                if tab == 0 {
                    webSection
                } else if tab == 1 {
                    networkSection
                } else {
                    localSection
                }

                Section {
                    Button(role: .destructive) {
                        let cleared = SlotConfig(index: slotIndex, name: "CH \(slotIndex + 1)", kind: .empty, platformLabel: "NONE", url: "")
                        onApply(cleared)
                        dismiss()
                    } label: {
                        Label(store.t("슬롯 비우기", "Clear Slot"), systemImage: "trash")
                    }
                }
            }
            .navigationTitle("CH \(slotIndex + 1) \(store.t("소스 설정", "Source"))")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(store.t("취소", "Cancel")) { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button(store.t("적용", "Apply")) { applyAndClose() }
                        .bold()
                }
            }
            .fileImporter(
                isPresented: $showFileImporter,
                allowedContentTypes: [.movie, .mpeg4Movie, .quickTimeMovie, .video],
                allowsMultipleSelection: false
            ) { result in
                if case .success(let urls) = result, let picked = urls.first {
                    isCopyingFile = true
                    copyErrorMessage = ""
                    Task.detached(priority: .userInitiated) {
                        let copiedRel = Self.copyLocalVideoToSandbox(picked)
                        await MainActor.run {
                            isCopyingFile = false
                            if let rel = copiedRel {
                                localPath = rel
                                if name.isEmpty || name.hasPrefix("CH ") {
                                    name = picked.deletingPathExtension().lastPathComponent
                                }
                            } else {
                                copyErrorMessage = store.t("영상 파일 복사에 실패했습니다.", "Failed to copy video file.")
                            }
                        }
                    }
                }
            }
        }
    }

    private var webSection: some View {
        Section(store.t("웹 스트리밍 (YouTube / Twitch / SOOP)", "Web Streaming")) {
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 6) {
                    webQuickBtn("YouTube", "https://www.youtube.com/live")
                    webQuickBtn("Twitch", "https://www.twitch.tv/")
                    webQuickBtn("SOOP", "https://play.sooplive.co.kr/")
                    webQuickBtn("Kick", "https://kick.com/")
                    webQuickBtn("X", "https://x.com/")
                    webQuickBtn("Facebook", "https://www.facebook.com/live/")
                }
            }
            TextField("https://...", text: $webUrl)
                .keyboardType(.URL)
                .autocorrectionDisabled()
                .textInputAutocapitalization(.never)
                .font(.system(.callout, design: .monospaced))
            Toggle(store.t("웹 UI 크롭(✂) — 영상만 확대", "Web UI Crop (✂)"), isOn: $webCrop)
            Toggle(store.t("데스크톱 Safari 모드로 열기 (권장)", "Desktop Safari User-Agent"), isOn: $desktopUA)
        }
    }

    private var networkSection: some View {
        Section(store.t("네트워크 스트림 (SRT / RTMP / HLS)", "Network Stream")) {
            Picker(store.t("프로토콜", "Protocol"), selection: $netKind) {
                Text("SRT").tag(SourceKind.srt)
                Text("RTMP").tag(SourceKind.rtmp)
                Text("HLS (.m3u8)").tag(SourceKind.hls)
            }
            .pickerStyle(.segmented)

            TextField(
                netKind == .srt ? "srt://host:9000" : (netKind == .rtmp ? "rtmp://host/live/key" : "https://.../stream.m3u8"),
                text: $netUrl
            )
            .keyboardType(.URL)
            .autocorrectionDisabled()
            .textInputAutocapitalization(.never)
            .font(.system(.callout, design: .monospaced))

            if netKind == .srt {
                HStack {
                    Text("Latency (ms)")
                    Spacer()
                    TextField("120", text: $srtLatency)
                        .keyboardType(.numberPad)
                        .multilineTextAlignment(.trailing)
                        .frame(width: 90)
                }
                TextField(store.t("Stream ID (선택)", "Stream ID (optional)"), text: $srtStreamId)
                    .autocorrectionDisabled()
                    .textInputAutocapitalization(.never)
                SecureField(store.t("Passphrase (10~79자, 선택)", "Passphrase (10-79 chars, optional)"), text: $srtPassphrase)
                    .autocorrectionDisabled()
                    .textInputAutocapitalization(.never)
            }
        }
    }

    private var localSection: some View {
        Section(store.t("로컬 영상 파일 (파일 앱)", "Local Video File")) {
            Button {
                showFileImporter = true
            } label: {
                Label(store.t("파일 앱에서 영상 선택 (.mp4 / .mov / .mkv / .ts)", "Pick Video from Files"), systemImage: "folder")
            }
            .disabled(isCopyingFile)
            if isCopyingFile {
                HStack(spacing: 8) {
                    ProgressView()
                    Text(store.t("영상 파일 준비 중...", "Importing video file..."))
                        .font(.caption)
                        .foregroundColor(.secondary)
                }
            }
            if !copyErrorMessage.isEmpty {
                Text(copyErrorMessage)
                    .font(.caption)
                    .foregroundColor(.red)
            }
            if !localPath.isEmpty {
                Text(URL(fileURLWithPath: localPath).lastPathComponent)
                    .font(.system(.caption, design: .monospaced))
                    .foregroundColor(.secondary)
            }
            Toggle(store.t("반복 재생 (Loop)", "Loop"), isOn: $localLoop)
            Picker(store.t("재생 배속", "Speed"), selection: $localSpeed) {
                Text("0.5x").tag(0.5)
                Text("1.0x").tag(1.0)
                Text("1.5x").tag(1.5)
                Text("2.0x").tag(2.0)
            }
            .pickerStyle(.segmented)
        }
    }

    private func webQuickBtn(_ label: String, _ defaultUrl: String) -> some View {
        Button {
            webPlatform = label
            webUrl = defaultUrl
        } label: {
            Text(label)
                .font(.caption.bold())
                .padding(.horizontal, 10)
                .padding(.vertical, 6)
                .background(Color.accentColor.opacity(0.16))
                .cornerRadius(6)
        }
        .buttonStyle(.plain)
    }

    /// Copies the picked video on a background thread and returns a stable relative path ("LocalVideos/<file>")
    /// that remains valid across app updates and 7-day sideload re-installations.
    private static func copyLocalVideoToSandbox(_ src: URL) -> String? {
        let scoped = src.startAccessingSecurityScopedResource()
        defer { if scoped { src.stopAccessingSecurityScopedResource() } }
        let videosDir = LocalVideoPathHelper.localVideosDir
        let fileName = src.lastPathComponent
        let dst = videosDir.appendingPathComponent(fileName)
        if FileManager.default.fileExists(atPath: dst.path) {
            try? FileManager.default.removeItem(at: dst)
        }
        do {
            try FileManager.default.copyItem(at: src, to: dst)
            return "LocalVideos/\(fileName)"
        } catch {
            return nil
        }
    }

    private func detectWebPlatform(_ url: String, fallback: String) -> String {
        let low = url.lowercased()
        if low.contains("youtube.com") || low.contains("youtu.be") { return "YouTube" }
        if low.contains("twitch.tv") { return "Twitch" }
        if low.contains("sooplive") || low.contains("afreecatv") { return "SOOP" }
        if low.contains("kick.com") { return "Kick" }
        if low.contains("x.com") || low.contains("twitter.com") { return "X" }
        if low.contains("facebook.com") || low.contains("fb.watch") { return "Facebook" }
        return fallback
    }

    private func applyAndClose() {
        let finalName = name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            ? "CH \(slotIndex + 1)"
            : name.trimmingCharacters(in: .whitespacesAndNewlines)

        var cfg = SlotConfig(index: slotIndex, name: finalName, volumeGain: Int(volumeGain))
        if tab == 0 {
            let u = webUrl.trimmingCharacters(in: .whitespacesAndNewlines)
            cfg.kind = .web
            cfg.url = u
            cfg.platformLabel = detectWebPlatform(u, fallback: webPlatform)
            cfg.webCropEnabled = webCrop
            cfg.useDesktopUserAgent = desktopUA
        } else if tab == 1 {
            cfg.kind = netKind
            cfg.url = netUrl.trimmingCharacters(in: .whitespacesAndNewlines)
            cfg.platformLabel = netKind.rawValue.uppercased()
            cfg.srtLatencyMs = max(20, min(8000, Int(srtLatency) ?? 120))
            cfg.srtStreamId = srtStreamId.trimmingCharacters(in: .whitespacesAndNewlines)
            cfg.srtPassphrase = srtPassphrase.trimmingCharacters(in: .whitespacesAndNewlines)
        } else {
            cfg.kind = .local
            cfg.url = localPath
            cfg.platformLabel = "LOCAL"
            cfg.localLoop = localLoop
            cfg.localSpeed = localSpeed
        }

        onApply(cfg)
        dismiss()
    }
}
