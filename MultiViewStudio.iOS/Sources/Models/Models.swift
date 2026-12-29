import Foundation
import SwiftUI

enum SourceKind: String, Codable, CaseIterable, Identifiable {
    case empty = "Empty"
    case web = "Web"
    case srt = "Srt"
    case rtmp = "Rtmp"
    case hls = "Hls"
    case local = "Local"
    // Desktop-only kinds kept for seamless preset JSON import
    case omt = "Omt"
    case ndi = "Ndi"

    var id: String { rawValue }

    init(from decoder: Decoder) throws {
        let c = try decoder.singleValueContainer()
        if let str = try? c.decode(String.self) {
            self = SourceKind.allCases.first(where: { $0.rawValue.caseInsensitiveCompare(str) == .orderedSame }) ?? .empty
            return
        }
        if let idx = try? c.decode(Int.self) {
            switch idx {
            case 1: self = .web
            case 2: self = .omt
            case 3: self = .ndi
            case 4: self = .srt
            case 5: self = .rtmp
            case 6: self = .local
            case 7: self = .hls
            default: self = .empty
            }
            return
        }
        self = .empty
    }
}

enum LayoutMode: String, Codable, CaseIterable, Identifiable {
    case grid2x2 = "Grid2x2"
    case grid3x3 = "Grid3x3"
    case top2Bottom5 = "Top2Bottom5"
    case top1Bottom2 = "Top1Bottom2"
    // Legacy desktop value retained for safe JSON import
    case top2Bottom4 = "Top2Bottom4"

    var id: String { rawValue }

    init(from decoder: Decoder) throws {
        let c = try decoder.singleValueContainer()
        if let str = try? c.decode(String.self) {
            if let exact = LayoutMode.allCases.first(where: { $0.rawValue.caseInsensitiveCompare(str) == .orderedSame }) {
                self = exact
            } else if str.caseInsensitiveCompare("Main1Plus5") == .orderedSame || str.caseInsensitiveCompare("Main1Plus7") == .orderedSame {
                self = .top2Bottom5
            } else {
                self = .grid2x2
            }
            return
        }
        if let idx = try? c.decode(Int.self) {
            switch idx {
            case 0: self = .grid2x2
            case 1: self = .grid3x3
            case 2, 3, 5, 6: self = .top2Bottom5
            case 7: self = .top1Bottom2
            default: self = .grid2x2
            }
            return
        }
        self = .grid2x2
    }

    var normalized: LayoutMode {
        switch self {
        case .top2Bottom4: return .top2Bottom5
        default: return self
        }
    }

    var label: String {
        switch normalized {
        case .grid2x2: return "2×2"
        case .grid3x3: return "3×3"
        case .top2Bottom5: return "2+5"
        case .top1Bottom2: return "1+2"
        case .top2Bottom4: return "2+5"
        }
    }

    var visibleSlotCount: Int {
        switch normalized {
        case .top1Bottom2: return 3
        case .grid2x2: return 4
        case .top2Bottom5, .top2Bottom4: return 7
        case .grid3x3: return 9
        }
    }
}

struct SlotConfig: Codable, Identifiable, Equatable {
    var id: Int { index }
    var index: Int
    var name: String
    var kind: SourceKind
    var platformLabel: String
    var url: String
    var volumeGain: Int
    var webCropEnabled: Bool
    var useDesktopUserAgent: Bool
    var srtLatencyMs: Int
    var srtStreamId: String
    var srtPassphrase: String
    var localLoop: Bool
    var localSpeed: Double
    var enableBlackAlert: Bool

    enum CodingKeys: String, CodingKey {
        case index = "Index"
        case name = "Name"
        case kind = "Kind"
        case platformLabel = "PlatformLabel"
        case url = "Url"
        case volumeGain = "VolumeGain"
        case webCropEnabled = "WebCropEnabled"
        case useDesktopUserAgent = "UseDesktopUserAgent"
        case srtLatencyMs = "SrtLatencyMs"
        case srtStreamId = "SrtStreamId"
        case srtPassphrase = "SrtPassphrase"
        case localLoop = "LocalLoop"
        case localSpeed = "LocalSpeed"
        case enableBlackAlert = "EnableBlackAlert"
    }

    init(
        index: Int,
        name: String = "CH 1",
        kind: SourceKind = .empty,
        platformLabel: String = "NONE",
        url: String = "",
        volumeGain: Int = 100,
        webCropEnabled: Bool = false,
        useDesktopUserAgent: Bool = true,
        srtLatencyMs: Int = 120,
        srtStreamId: String = "",
        srtPassphrase: String = "",
        localLoop: Bool = true,
        localSpeed: Double = 1.0,
        enableBlackAlert: Bool = true
    ) {
        self.index = index
        self.name = name
        self.kind = kind
        self.platformLabel = platformLabel
        self.url = url
        self.volumeGain = volumeGain
        self.webCropEnabled = webCropEnabled
        self.useDesktopUserAgent = useDesktopUserAgent
        self.srtLatencyMs = srtLatencyMs
        self.srtStreamId = srtStreamId
        self.srtPassphrase = srtPassphrase
        self.localLoop = localLoop
        self.localSpeed = localSpeed
        self.enableBlackAlert = enableBlackAlert
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        index = try c.decodeIfPresent(Int.self, forKey: .index) ?? 0
        name = try c.decodeIfPresent(String.self, forKey: .name) ?? "CH \(index + 1)"
        kind = try c.decodeIfPresent(SourceKind.self, forKey: .kind) ?? .empty
        platformLabel = try c.decodeIfPresent(String.self, forKey: .platformLabel) ?? "NONE"
        url = try c.decodeIfPresent(String.self, forKey: .url) ?? ""
        volumeGain = try c.decodeIfPresent(Int.self, forKey: .volumeGain) ?? 100
        webCropEnabled = try c.decodeIfPresent(Bool.self, forKey: .webCropEnabled) ?? false
        useDesktopUserAgent = try c.decodeIfPresent(Bool.self, forKey: .useDesktopUserAgent) ?? true
        srtLatencyMs = try c.decodeIfPresent(Int.self, forKey: .srtLatencyMs) ?? 120
        srtStreamId = try c.decodeIfPresent(String.self, forKey: .srtStreamId) ?? ""
        let rawPass = try c.decodeIfPresent(String.self, forKey: .srtPassphrase) ?? ""
        // Ignore Windows DPAPI blobs if imported from a raw Windows presets.json
        srtPassphrase = rawPass.hasPrefix("dpapi:") ? "" : rawPass
        localLoop = try c.decodeIfPresent(Bool.self, forKey: .localLoop) ?? true
        localSpeed = try c.decodeIfPresent(Double.self, forKey: .localSpeed) ?? 1.0
        enableBlackAlert = try c.decodeIfPresent(Bool.self, forKey: .enableBlackAlert) ?? true
    }

    var badgeColor: Color {
        switch platformLabel.uppercased() {
        case "YOUTUBE": return Color(hex: "#EF4444")
        case "TWITCH": return Color(hex: "#9333EA")
        case "SOOP": return Color(hex: "#2563EB")
        case "KICK": return Color(hex: "#16A34A")
        case "X": return Color(hex: "#334155")
        case "FACEBOOK": return Color(hex: "#1D4ED8")
        case "SRT": return Color(hex: "#10B981")
        case "RTMP": return Color(hex: "#F59E0B")
        case "HLS": return Color(hex: "#06B6D4")
        case "LOCAL": return Color(hex: "#EC4899")
        default: return Color(hex: "#475569")
        }
    }

    var sanitizedUrlForDisplay: String {
        UrlSanitizer.sanitize(url)
    }
}

struct PresetProfile: Codable, Identifiable, Equatable {
    var id: String { name }
    var name: String
    var layout: LayoutMode
    var slots: [SlotConfig]

    enum CodingKeys: String, CodingKey {
        case name = "Name"
        case layout = "Layout"
        case slots = "Slots"
    }

    mutating func ensureNineSlots() {
        while slots.count < 9 {
            let idx = slots.count
            slots.append(SlotConfig(index: idx, name: "CH \(idx + 1)", kind: .empty, platformLabel: "NONE"))
        }
        for i in 0..<slots.count {
            slots[i].index = i
        }
    }

    static func createDefaults() -> [PresetProfile] {
        let baseSlots: [SlotConfig] = [
            SlotConfig(index: 0, name: "CH 1", kind: .web, platformLabel: "YouTube", url: "https://www.youtube.com/live"),
            SlotConfig(index: 1, name: "CH 2", kind: .web, platformLabel: "Twitch", url: "https://www.twitch.tv/"),
            SlotConfig(index: 2, name: "CH 3", kind: .web, platformLabel: "SOOP", url: "https://www.sooplive.co.kr/"),
            SlotConfig(index: 3, name: "CH 4", kind: .srt, platformLabel: "SRT", url: ""),
            SlotConfig(index: 4, name: "CH 5", kind: .rtmp, platformLabel: "RTMP", url: ""),
            SlotConfig(index: 5, name: "CH 6", kind: .hls, platformLabel: "HLS", url: ""),
            SlotConfig(index: 6, name: "CH 7", kind: .web, platformLabel: "Kick", url: "https://kick.com/"),
            SlotConfig(index: 7, name: "CH 8", kind: .web, platformLabel: "X", url: "https://x.com/"),
            SlotConfig(index: 8, name: "CH 9", kind: .local, platformLabel: "LOCAL", url: "")
        ]

        return [
            PresetProfile(name: "기본 멀티뷰 (2x2)", layout: .grid2x2, slots: baseSlots),
            PresetProfile(name: "멀티뷰 관제 (3x3)", layout: .grid3x3, slots: baseSlots),
            PresetProfile(name: "빅2 + 스몰5 관제 (2+5)", layout: .top2Bottom5, slots: baseSlots)
        ]
    }
}

struct AppSettings: Codable, Equatable {
    var language: String = "ko"
    var isDarkTheme: Bool = true
    var lastLayout: LayoutMode = .grid2x2
    var lastPresetName: String = "기본 멀티뷰 (2x2)"
    var showStatsOverlay: Bool = true
    var cleanView: Bool = false
    var touchLock: Bool = false
    var showClock: Bool = true
    var keepScreenAwake: Bool = true
    var autoReconnectSeconds: Int = 3
}

enum UrlSanitizer {
    private static let queryRegex = try? NSRegularExpression(
        pattern: "([?&](?:passphrase|streamid|pwd|password|token|access_token|secret|key|apikey|api_key|auth|sig)=)([^&\\s]+)",
        options: [.caseInsensitive]
    )
    private static let authRegex = try? NSRegularExpression(
        pattern: "(://[^/\\s:@]+:)([^/\\s@]+)(@)",
        options: [.caseInsensitive]
    )

    static func sanitize(_ url: String) -> String {
        guard !url.isEmpty else { return url }
        var out = url
        if let queryRegex {
            let range = NSRange(out.startIndex..<out.endIndex, in: out)
            out = queryRegex.stringByReplacingMatches(in: out, options: [], range: range, withTemplate: "$1***")
        }
        if let authRegex {
            let range = NSRange(out.startIndex..<out.endIndex, in: out)
            out = authRegex.stringByReplacingMatches(in: out, options: [], range: range, withTemplate: "$1***$3")
        }
        return out
    }
}

enum LocalVideoPathHelper {
    static var localVideosDir: URL {
        let docs = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask).first!
        let dir = docs.appendingPathComponent("LocalVideos", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    /// Resolves both stable relative paths ("LocalVideos/<file>") and legacy absolute sandbox paths
    /// so saved local video slots keep working across app updates and 7-day sideload re-installs.
    static func resolveUrl(for storedPath: String) -> URL? {
        let trimmed = storedPath.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        if trimmed.hasPrefix("file://"), let u = URL(string: trimmed) {
            if FileManager.default.fileExists(atPath: u.path) { return u }
            let fallback = localVideosDir.appendingPathComponent(u.lastPathComponent)
            return FileManager.default.fileExists(atPath: fallback.path) ? fallback : u
        }
        if trimmed.hasPrefix("LocalVideos/") {
            let docs = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask).first!
            return docs.appendingPathComponent(trimmed)
        }
        if FileManager.default.fileExists(atPath: trimmed) {
            return URL(fileURLWithPath: trimmed)
        }
        // Fallback when container UUID changed after re-sideload
        let fileName = URL(fileURLWithPath: trimmed).lastPathComponent
        let candidate = localVideosDir.appendingPathComponent(fileName)
        return FileManager.default.fileExists(atPath: candidate.path) ? candidate : URL(fileURLWithPath: trimmed)
    }
}

extension Color {
    init(hex: String) {
        let cleaned = hex.trimmingCharacters(in: CharacterSet.alphanumerics.inverted)
        var int: UInt64 = 0
        Scanner(string: cleaned).scanHexInt64(&int)
        let r, g, b: UInt64
        switch cleaned.count {
        case 6:
            (r, g, b) = ((int >> 16) & 0xFF, (int >> 8) & 0xFF, int & 0xFF)
        default:
            (r, g, b) = (71, 85, 105)
        }
        self.init(.sRGB, red: Double(r) / 255, green: Double(g) / 255, blue: Double(b) / 255, opacity: 1)
    }
}
