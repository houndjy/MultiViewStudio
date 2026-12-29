import Foundation
import SwiftUI
import WebKit

struct AppPalette {
    let appBg: Color
    let topbarBg: Color
    let panelBg: Color
    let slotBg: Color
    let slotHeaderBg: Color
    let inputBg: Color
    let buttonBg: Color
    let border: Color
    let textPrimary: Color
    let textMuted: Color
    let accent: Color
    let audioActive: Color
    let danger: Color

    static func forTheme(dark: Bool) -> AppPalette {
        if dark {
            return AppPalette(
                appBg: Color(hex: "#0A0E17"),
                topbarBg: Color(hex: "#121826"),
                panelBg: Color(hex: "#151C2B"),
                slotBg: Color(hex: "#0D121D"),
                slotHeaderBg: Color(hex: "#1A2233"),
                inputBg: Color(hex: "#101624"),
                buttonBg: Color(hex: "#202A3E"),
                border: Color(hex: "#2B374F"),
                textPrimary: Color(hex: "#EEF2F8"),
                textMuted: Color(hex: "#8A9BB5"),
                accent: Color(hex: "#2563EB"),
                audioActive: Color(hex: "#22C55E"),
                danger: Color(hex: "#EF4444")
            )
        } else {
            return AppPalette(
                appBg: Color(hex: "#EDF2F7"),
                topbarBg: Color(hex: "#FFFFFF"),
                panelBg: Color(hex: "#F8FAFC"),
                slotBg: Color(hex: "#FFFFFF"),
                slotHeaderBg: Color(hex: "#F1F5F9"),
                inputBg: Color(hex: "#F1F5F9"),
                buttonBg: Color(hex: "#E2E8F0"),
                border: Color(hex: "#CBD5E1"),
                textPrimary: Color(hex: "#0F172A"),
                textMuted: Color(hex: "#64748B"),
                accent: Color(hex: "#2563EB"),
                audioActive: Color(hex: "#16A34A"),
                danger: Color(hex: "#DC2626")
            )
        }
    }
}

@MainActor
final class PresetStore: ObservableObject {
    @Published var settings: AppSettings
    @Published var presets: [PresetProfile]
    @Published var currentPresetIndex: Int = 0
    @Published var layout: LayoutMode
    @Published var activeAudioSlots: Set<Int> = []
    @Published var sleepingSlots: Set<Int> = []
    @Published var maximizedSlotIndex: Int? = nil
    @Published var reloadTokens: [Int: UUID] = [:]
    @Published var backTokens: [Int: UUID] = [:]
    @Published var toastMessage: String = ""

    private var toastTask: Task<Void, Never>?

    private static var dataDir: URL {
        let docs = FileManager.default.urls(for: .documentDirectory, in: .userDomainMask).first!
        let dir = docs.appendingPathComponent("MultiViewStudio_Data", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    private static var settingsFile: URL { dataDir.appendingPathComponent("settings.json") }
    private static var presetsFile: URL { dataDir.appendingPathComponent("presets.json") }

    init() {
        let loadedSettings = Self.loadSettingsFromDisk()
        var loadedPresets = Self.loadPresetsFromDisk()
        for i in loadedPresets.indices {
            loadedPresets[i].ensureNineSlots()
        }

        self.settings = loadedSettings
        self.presets = loadedPresets
        if let idx = loadedPresets.firstIndex(where: { $0.name == loadedSettings.lastPresetName }) {
            self.currentPresetIndex = idx
        } else {
            self.currentPresetIndex = 0
        }
        self.layout = loadedSettings.lastLayout.normalized
    }

    var currentPreset: PresetProfile {
        get {
            guard presets.indices.contains(currentPresetIndex) else {
                return PresetProfile.createDefaults()[0]
            }
            return presets[currentPresetIndex]
        }
        set {
            guard presets.indices.contains(currentPresetIndex) else { return }
            presets[currentPresetIndex] = newValue
            saveAll()
        }
    }

    var isEnglish: Bool { settings.language.lowercased() == "en" }
    func t(_ ko: String, _ en: String) -> String { isEnglish ? en : ko }

    func showToast(_ msg: String) {
        toastMessage = msg
        toastTask?.cancel()
        toastTask = Task {
            try? await Task.sleep(nanoseconds: 2_600_000_000)
            if !Task.isCancelled {
                toastMessage = ""
            }
        }
    }

    var isAllSleeping: Bool {
        let activeIndices = (0..<layout.visibleSlotCount).filter { idx in
            guard currentPreset.slots.indices.contains(idx) else { return false }
            let s = currentPreset.slots[idx]
            return s.kind != .empty && !s.url.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        }
        return !activeIndices.isEmpty && activeIndices.allSatisfy { sleepingSlots.contains($0) }
    }

    func selectPreset(index: Int) {
        guard presets.indices.contains(index) else { return }
        currentPresetIndex = index
        layout = presets[index].layout.normalized
        maximizedSlotIndex = nil
        sleepingSlots.removeAll()
        let visible = layout.visibleSlotCount
        activeAudioSlots = activeAudioSlots.filter { $0 < visible }
        saveAll()
        showToast(t("프리셋: \(presets[index].name)", "Preset: \(presets[index].name)"))
    }

    func setLayout(_ mode: LayoutMode) {
        layout = mode.normalized
        maximizedSlotIndex = nil
        let visible = layout.visibleSlotCount
        activeAudioSlots = activeAudioSlots.filter { $0 < visible }
        if presets.indices.contains(currentPresetIndex) {
            presets[currentPresetIndex].layout = layout
        }
        saveAll()

        let activeWebCount = currentPreset.slots.prefix(layout.visibleSlotCount)
            .filter { $0.kind == .web && !sleepingSlots.contains($0.index) && !$0.url.isEmpty }
            .count
        if activeWebCount >= 5 {
            showToast(t("iOS 메모리 보호: 안 보는 웹 슬롯은 ⏸ 절전 권장", "iOS RAM tip: sleep unused web slots (⏸)"))
        }
    }

    func toggleAudio(slotIndex: Int, multi: Bool = false) {
        guard currentPreset.slots.indices.contains(slotIndex) else { return }
        if multi {
            if activeAudioSlots.contains(slotIndex) {
                activeAudioSlots.remove(slotIndex)
            } else {
                activeAudioSlots.insert(slotIndex)
            }
        } else {
            if activeAudioSlots.count == 1 && activeAudioSlots.contains(slotIndex) {
                activeAudioSlots.removeAll()
                showToast(t("전체 음소거", "All Muted"))
            } else {
                activeAudioSlots = [slotIndex]
                let name = currentPreset.slots[slotIndex].name
                showToast(t("🔊 CH \(slotIndex + 1) (\(name)) 솔로", "🔊 CH \(slotIndex + 1) (\(name)) Solo"))
            }
        }
    }

    func muteAll() {
        activeAudioSlots.removeAll()
        showToast(t("전체 음소거", "All Muted"))
    }

    func toggleSleep(slotIndex: Int) {
        if sleepingSlots.contains(slotIndex) {
            sleepingSlots.remove(slotIndex)
        } else {
            sleepingSlots.insert(slotIndex)
            activeAudioSlots.remove(slotIndex)
        }
    }

    func toggleSleepAll() {
        if isAllSleeping {
            sleepingSlots.removeAll()
            showToast(t("▶ 모든 슬롯 복귀", "▶ All slots resumed"))
        } else {
            activeAudioSlots.removeAll()
            for i in 0..<9 {
                if currentPreset.slots.indices.contains(i),
                   currentPreset.slots[i].kind != .empty,
                   !currentPreset.slots[i].url.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                    sleepingSlots.insert(i)
                }
            }
            showToast(t("⏸ 모든 슬롯 일괄 절전", "⏸ All slots sleeping"))
        }
    }

    func updateSlotUrl(slotIndex: Int, url: String) {
        guard presets.indices.contains(currentPresetIndex),
              presets[currentPresetIndex].slots.indices.contains(slotIndex) else { return }
        presets[currentPresetIndex].slots[slotIndex].url = url
        saveAll()
    }

    func toggleCrop(slotIndex: Int) {
        guard presets.indices.contains(currentPresetIndex),
              presets[currentPresetIndex].slots.indices.contains(slotIndex) else { return }
        presets[currentPresetIndex].slots[slotIndex].webCropEnabled.toggle()
        saveAll()
    }

    func updateSlot(_ config: SlotConfig) {
        guard presets.indices.contains(currentPresetIndex),
              presets[currentPresetIndex].slots.indices.contains(config.index) else { return }
        presets[currentPresetIndex].slots[config.index] = config
        sleepingSlots.remove(config.index)
        if config.kind == .empty {
            activeAudioSlots.remove(config.index)
        }
        reloadTokens[config.index] = UUID()
        saveAll()
        pruneUnusedLocalVideos()
    }

    /// Updates slot metadata/playback flags (e.g. local Loop/Speed) without triggering a full stream reload.
    func updateSlotInPlace(_ config: SlotConfig) {
        guard presets.indices.contains(currentPresetIndex),
              presets[currentPresetIndex].slots.indices.contains(config.index) else { return }
        presets[currentPresetIndex].slots[config.index] = config
        saveAll()
    }

    func syncSlot(_ slotIndex: Int) {
        reloadTokens[slotIndex] = UUID()
    }

    func syncAllVisible() {
        for i in 0..<layout.visibleSlotCount where !sleepingSlots.contains(i) {
            reloadTokens[i] = UUID()
        }
        showToast(t("전체 라이브 동기화 실행", "Synced all live slots"))
    }

    func goBackWeb(_ slotIndex: Int) {
        backTokens[slotIndex] = UUID()
    }

    private func uniquePresetName(_ baseName: String) -> String {
        let base = baseName.trimmingCharacters(in: .whitespacesAndNewlines)
        let seed = base.isEmpty ? "프리셋 \(presets.count + 1)" : base
        if !presets.contains(where: { $0.name.caseInsensitiveCompare(seed) == .orderedSame }) {
            return seed
        }
        var n = 2
        while presets.contains(where: { $0.name.caseInsensitiveCompare("\(seed) (\(n))") == .orderedSame }) {
            n += 1
        }
        return "\(seed) (\(n))"
    }

    func addPreset(name: String) {
        let finalName = uniquePresetName(name)
        var copy = currentPreset
        copy.name = finalName
        copy.layout = layout
        presets.append(copy)
        currentPresetIndex = presets.count - 1
        saveAll()
    }

    func renameCurrentPreset(to newName: String) {
        guard presets.indices.contains(currentPresetIndex) else { return }
        let trimmed = newName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        if presets.enumerated().contains(where: { $0.offset != currentPresetIndex && $0.element.name.caseInsensitiveCompare(trimmed) == .orderedSame }) {
            showToast(t("이미 같은 이름의 프리셋이 있습니다", "Preset name already exists"))
            return
        }
        presets[currentPresetIndex].name = trimmed
        saveAll()
        showToast(t("프리셋 이름 변경됨: \(trimmed)", "Renamed preset: \(trimmed)"))
    }

    func duplicateCurrentPreset() {
        addPreset(name: "\(currentPreset.name) (복사본)")
        showToast(t("프리셋 복제됨: \(currentPreset.name)", "Duplicated preset: \(currentPreset.name)"))
    }

    func deleteCurrentPreset() {
        guard presets.count > 1, presets.indices.contains(currentPresetIndex) else { return }
        presets.remove(at: currentPresetIndex)
        currentPresetIndex = max(0, currentPresetIndex - 1)
        layout = presets[currentPresetIndex].layout.normalized
        maximizedSlotIndex = nil
        sleepingSlots.removeAll()
        activeAudioSlots = activeAudioSlots.filter { $0 < layout.visibleSlotCount }
        saveAll()
        pruneUnusedLocalVideos()
    }

    func pruneUnusedLocalVideos() {
        let dir = LocalVideoPathHelper.localVideosDir
        guard let existing = try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil) else { return }
        let referenced = Set(
            presets.flatMap { $0.slots }
                .filter { $0.kind == .local && !$0.url.isEmpty }
                .map { URL(fileURLWithPath: $0.url).lastPathComponent }
        )
        for file in existing where !referenced.contains(file.lastPathComponent) {
            try? FileManager.default.removeItem(at: file)
        }
    }

    /// Imports either a single exported Desktop PresetProfile JSON or an array of PresetProfiles.
    func importDesktopPresetJson(from url: URL) -> Bool {
        let scoped = url.startAccessingSecurityScopedResource()
        defer { if scoped { url.stopAccessingSecurityScopedResource() } }
        guard let data = try? Data(contentsOf: url) else {
            showToast(t("⚠ JSON 파일을 읽을 수 없습니다", "⚠ Failed to read JSON file"))
            return false
        }

        let decoder = JSONDecoder()
        if var single = try? decoder.decode(PresetProfile.self, from: data) {
            single.ensureNineSlots()
            single.layout = single.layout.normalized
            single.name = uniquePresetName(single.name)
            presets.append(single)
            currentPresetIndex = presets.count - 1
            layout = single.layout
            maximizedSlotIndex = nil
            sleepingSlots.removeAll()
            activeAudioSlots = activeAudioSlots.filter { $0 < layout.visibleSlotCount }
            saveAll()
            showToast(t("프리셋 가져오기 완료: \(single.name)", "Imported preset: \(single.name)"))
            return true
        }
        if var list = try? decoder.decode([PresetProfile].self, from: data), !list.isEmpty {
            for i in list.indices {
                list[i].ensureNineSlots()
                list[i].layout = list[i].layout.normalized
                list[i].name = uniquePresetName(list[i].name)
            }
            presets.append(contentsOf: list)
            currentPresetIndex = presets.count - list.count
            layout = presets[currentPresetIndex].layout
            maximizedSlotIndex = nil
            sleepingSlots.removeAll()
            activeAudioSlots = activeAudioSlots.filter { $0 < layout.visibleSlotCount }
            saveAll()
            showToast(t("프리셋 \(list.count)개 가져오기 완료", "Imported \(list.count) presets"))
            return true
        }
        showToast(t("⚠ 올바른 프리셋 JSON 형식이 아닙니다", "⚠ Invalid preset JSON format"))
        return false
    }

    func exportCurrentPresetJson() -> URL? {
        var safe = currentPreset
        // Strip passphrases and sanitize URL credentials before exporting shareable JSON
        for i in safe.slots.indices {
            safe.slots[i].srtPassphrase = ""
            safe.slots[i].url = UrlSanitizer.sanitize(safe.slots[i].url)
        }
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted]
        guard let data = try? encoder.encode(safe) else { return nil }
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "-_ ()"))
        let cleaned = safe.name.unicodeScalars.map { allowed.contains($0) ? Character($0) : "_" }
        let baseName = String(cleaned).trimmingCharacters(in: .whitespacesAndNewlines)
        let safeFileName = (baseName.isEmpty ? "preset" : baseName) + ".json"
        let outUrl = FileManager.default.temporaryDirectory.appendingPathComponent(safeFileName)
        do {
            try data.write(to: outUrl, options: .atomic)
            return outUrl
        } catch {
            return nil
        }
    }

    func clearAllWebSessions() {
        let types = WKWebsiteDataStore.allWebsiteDataTypes()
        WKWebsiteDataStore.default().removeData(ofTypes: types, modifiedSince: .distantPast) { }
        showToast(t("모든 웹 로그인 세션/쿠키 삭제됨", "All web sessions & cookies cleared"))
    }

    func saveAll() {
        settings.lastLayout = layout
        if presets.indices.contains(currentPresetIndex) {
            settings.lastPresetName = presets[currentPresetIndex].name
            presets[currentPresetIndex].layout = layout
        }
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted]
        if let sData = try? encoder.encode(settings) {
            try? sData.write(to: Self.settingsFile, options: .atomic)
        }
        if let pData = try? encoder.encode(presets) {
            try? pData.write(to: Self.presetsFile, options: .atomic)
        }
    }

    private static func loadSettingsFromDisk() -> AppSettings {
        guard let data = try? Data(contentsOf: settingsFile),
              let decoded = try? JSONDecoder().decode(AppSettings.self, from: data) else {
            return AppSettings()
        }
        return decoded
    }

    private static func loadPresetsFromDisk() -> [PresetProfile] {
        guard let data = try? Data(contentsOf: presetsFile),
              let decoded = try? JSONDecoder().decode([PresetProfile].self, from: data),
              !decoded.isEmpty else {
            return PresetProfile.createDefaults()
        }
        return decoded
    }
}
