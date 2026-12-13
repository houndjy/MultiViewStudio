import SwiftUI

struct MainView: View {
    @EnvironmentObject var store: PresetStore
    @Environment(\.horizontalSizeClass) private var hSizeClass

    @State private var editingSlotIndex: Int? = nil
    @State private var showSettings: Bool = false
    @State private var nowClock: String = Self.formatClock(Date())
    @State private var onAirRunning: Bool = false
    @State private var onAirElapsed: TimeInterval = 0
    @State private var onAirLastTick: Date = Date()

    private let clockTimer = Timer.publish(every: 0.25, on: .main, in: .common).autoconnect()
    private var palette: AppPalette { AppPalette.forTheme(dark: store.settings.isDarkTheme) }
    private var isCompact: Bool { hSizeClass == .compact }

    var body: some View {
        ZStack(alignment: .bottom) {
            VStack(spacing: 0) {
                if !store.settings.cleanView {
                    topToolbar
                }

                multiviewGrid
                    .padding(store.settings.cleanView ? 0 : 4)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            .background(palette.appBg.ignoresSafeArea())

            // Floating clean-view exit pill
            if store.settings.cleanView {
                HStack(spacing: 8) {
                    Button {
                        store.settings.cleanView = false
                        store.saveAll()
                    } label: {
                        Text(store.t("툴바 복귀", "Show Bar"))
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundColor(.white)
                            .padding(.horizontal, 10)
                            .padding(.vertical, 5)
                            .background(Color.black.opacity(0.65))
                            .cornerRadius(14)
                    }
                    if store.settings.touchLock {
                        Button {
                            store.settings.touchLock = false
                            store.saveAll()
                        } label: {
                            Text("🔒 \(store.t("잠금 해제", "Unlock"))")
                                .font(.system(size: 11, weight: .semibold))
                                .foregroundColor(.white)
                                .padding(.horizontal, 10)
                                .padding(.vertical, 5)
                                .background(palette.accent.opacity(0.85))
                                .cornerRadius(14)
                        }
                    }
                }
                .padding(.bottom, 10)
            }

            if !store.toastMessage.isEmpty {
                Text(store.toastMessage)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(.white)
                    .padding(.horizontal, 14)
                    .padding(.vertical, 7)
                    .background(Color.black.opacity(0.82))
                    .cornerRadius(16)
                    .padding(.bottom, store.settings.cleanView ? 44 : 16)
                    .transition(.opacity)
            }
        }
        .statusBarHidden(store.settings.cleanView)
        .onReceive(clockTimer) { date in
            let nextClock = Self.formatClock(date)
            if nextClock != nowClock {
                nowClock = nextClock
            }
            if onAirRunning {
                onAirElapsed += date.timeIntervalSince(onAirLastTick)
                onAirLastTick = date
            }
        }
        .sheet(isPresented: Binding(
            get: { editingSlotIndex != nil },
            set: { if !$0 { editingSlotIndex = nil } }
        )) {
            if let idx = editingSlotIndex, store.currentPreset.slots.indices.contains(idx) {
                SourcePickerSheet(slotIndex: idx, initialConfig: store.currentPreset.slots[idx]) { updated in
                    store.updateSlot(updated)
                }
                .environmentObject(store)
            }
        }
        .sheet(isPresented: $showSettings) {
            SettingsSheet()
                .environmentObject(store)
        }
    }

    private var topToolbar: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 6) {
                // Brand badge + version pill
                HStack(spacing: 4) {
                    Text("MV")
                        .font(.system(size: 11, weight: .bold))
                        .foregroundColor(.white)
                        .frame(width: 26, height: 26)
                        .background(palette.accent)
                        .cornerRadius(6)

                    if let ver = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String {
                        Text("v\(ver)")
                            .font(.system(size: 9.5, weight: .semibold, design: .monospaced))
                            .foregroundColor(palette.textMuted)
                            .padding(.horizontal, 5)
                            .padding(.vertical, 3)
                            .background(palette.inputBg)
                            .cornerRadius(4)
                            .overlay(RoundedRectangle(cornerRadius: 4).stroke(palette.border, lineWidth: 1))
                    }
                }

                // Preset Menu
                Menu {
                    ForEach(Array(store.presets.enumerated()), id: \.offset) { idx, preset in
                        Button {
                            store.selectPreset(index: idx)
                        } label: {
                            Label(preset.name, systemImage: idx == store.currentPresetIndex ? "checkmark" : "rectangle.grid.2x2")
                        }
                    }
                } label: {
                    HStack(spacing: 4) {
                        Text(store.currentPreset.name)
                            .font(.system(size: 11.5, weight: .semibold))
                            .lineLimit(1)
                        Image(systemName: "chevron.down")
                            .font(.system(size: 9))
                    }
                    .foregroundColor(palette.textPrimary)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 5)
                    .background(palette.inputBg)
                    .cornerRadius(6)
                    .overlay(RoundedRectangle(cornerRadius: 6).stroke(palette.border, lineWidth: 1))
                }

                // Layout Switcher (2x2, 3x3, 2+5 + 1+2 on compact iPhone)
                HStack(spacing: 2) {
                    if isCompact {
                        layoutBtn(.top1Bottom2)
                    }
                    layoutBtn(.grid2x2)
                    layoutBtn(.grid3x3)
                    layoutBtn(.top2Bottom5)
                }
                .padding(2)
                .background(palette.inputBg)
                .cornerRadius(6)
                .overlay(RoundedRectangle(cornerRadius: 6).stroke(palette.border, lineWidth: 1))

                // Live Digital Clock + Clickable On-Air Elapsed Timer
                if store.settings.showClock {
                    HStack(spacing: 6) {
                        Text("🕒 \(nowClock)")
                            .font(.system(size: 11.5, weight: .bold, design: .monospaced))
                            .foregroundColor(palette.textPrimary)

                        Text("⏱ \(Self.formatElapsed(onAirElapsed))")
                            .font(.system(size: 11, weight: .semibold, design: .monospaced))
                            .foregroundColor(onAirRunning ? .white : palette.textPrimary)
                            .padding(.horizontal, 6)
                            .padding(.vertical, 3)
                            .background(onAirRunning ? palette.accent : palette.buttonBg)
                            .cornerRadius(4)
                            .onTapGesture {
                                onAirRunning.toggle()
                                onAirLastTick = Date()
                            }
                            .onLongPressGesture {
                                onAirRunning = false
                                onAirElapsed = 0
                                store.showToast(store.t("타이머 00:00:00 리셋", "Timer Reset"))
                            }
                    }
                    .padding(.horizontal, 7)
                    .padding(.vertical, 3)
                    .background(palette.inputBg)
                    .cornerRadius(6)
                    .overlay(RoundedRectangle(cornerRadius: 6).stroke(palette.border, lineWidth: 1))
                }

                // Audio Status Pill
                Text(audioStatusSummary)
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundColor(store.activeAudioSlots.isEmpty ? palette.textMuted : palette.audioActive)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 5)
                    .background(palette.inputBg)
                    .cornerRadius(6)
                    .overlay(
                        RoundedRectangle(cornerRadius: 6)
                            .stroke(store.activeAudioSlots.isEmpty ? palette.border : palette.audioActive, lineWidth: 1)
                    )

                // Mute All -> Touch Lock Toggle -> Stats -> Clean -> Sync -> Theme -> Settings
                toolbarBtn(store.t("음소거", "Mute")) { store.muteAll() }

                toolbarBtn(
                    store.settings.touchLock ? store.t("🔒 잠금 ON", "🔒 Lock ON") : store.t("🔓 잠금 OFF", "🔓 Lock OFF"),
                    active: store.settings.touchLock
                ) {
                    store.settings.touchLock.toggle()
                    store.saveAll()
                    store.showToast(store.settings.touchLock ? store.t("🔒 터치 잠금 ON", "🔒 Touch Lock ON") : store.t("🔓 터치 잠금 OFF", "🔓 Touch Lock OFF"))
                }

                toolbarBtn(store.t("통계", "Stats"), active: store.settings.showStatsOverlay) {
                    store.settings.showStatsOverlay.toggle()
                    store.saveAll()
                }

                toolbarBtn(store.t("클린", "Clean"), active: store.settings.cleanView) {
                    store.settings.cleanView.toggle()
                    store.saveAll()
                }

                toolbarBtn(store.t("동기화", "Sync")) { store.syncAllVisible() }

                toolbarBtn(store.settings.isDarkTheme ? "☀️" : "🌙") {
                    store.settings.isDarkTheme.toggle()
                    store.saveAll()
                }

                toolbarBtn(store.t("⚙ 설정", "⚙ Set")) { showSettings = true }
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 6)
        }
        .background(palette.topbarBg)
        .overlay(Divider().background(palette.border), alignment: .bottom)
    }

    @ViewBuilder
    private var multiviewGrid: some View {
        if let maxIdx = store.maximizedSlotIndex {
            slotView(maxIdx)
        } else {
            GeometryReader { geo in
                let gap: CGFloat = 4
                switch store.layout.normalized {
                case .top1Bottom2:
                    let topH = max(60, (geo.size.height - gap) * 0.62)
                    let botH = max(60, geo.size.height - topH - gap)
                    VStack(spacing: gap) {
                        slotView(0).frame(height: topH)
                        HStack(spacing: gap) {
                            slotView(1)
                            slotView(2)
                        }.frame(height: botH)
                    }

                case .grid2x2:
                    VStack(spacing: gap) {
                        HStack(spacing: gap) { slotView(0); slotView(1) }
                        HStack(spacing: gap) { slotView(2); slotView(3) }
                    }

                case .grid3x3:
                    VStack(spacing: gap) {
                        HStack(spacing: gap) { slotView(0); slotView(1); slotView(2) }
                        HStack(spacing: gap) { slotView(3); slotView(4); slotView(5) }
                        HStack(spacing: gap) { slotView(6); slotView(7); slotView(8) }
                    }

                case .top2Bottom5, .top2Bottom4:
                    // Exact 5:2 height ratio so bottom 5 slots stay close to 16:9 on iPad landscape
                    let topH = max(80, (geo.size.height - gap) * (5.0 / 7.0))
                    let botH = max(60, geo.size.height - topH - gap)
                    VStack(spacing: gap) {
                        HStack(spacing: gap) {
                            slotView(0)
                            slotView(1)
                        }.frame(height: topH)

                        HStack(spacing: gap) {
                            slotView(2)
                            slotView(3)
                            slotView(4)
                            slotView(5)
                            slotView(6)
                        }.frame(height: botH)
                    }
                }
            }
        }
    }

    private func slotView(_ idx: Int) -> some View {
        SlotCardView(slotIndex: idx) {
            editingSlotIndex = idx
        }
    }

    private func layoutBtn(_ mode: LayoutMode) -> some View {
        let active = store.maximizedSlotIndex == nil && store.layout.normalized == mode
        return Button {
            store.setLayout(mode)
        } label: {
            Text(mode.label)
                .font(.system(size: 11, weight: active ? .bold : .medium))
                .foregroundColor(active ? .white : palette.textPrimary)
                .padding(.horizontal, 7)
                .padding(.vertical, 4)
                .background(active ? palette.accent : Color.clear)
                .cornerRadius(4)
        }
        .buttonStyle(.plain)
    }

    private func toolbarBtn(_ title: String, active: Bool = false, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 11, weight: active ? .bold : .medium))
                .foregroundColor(active ? .white : palette.textPrimary)
                .padding(.horizontal, 8)
                .padding(.vertical, 5)
                .background(active ? palette.accent : palette.buttonBg)
                .cornerRadius(6)
        }
        .buttonStyle(.plain)
    }

    private var audioStatusSummary: String {
        if store.activeAudioSlots.isEmpty {
            return store.t("🔇 음소거", "🔇 Muted")
        }
        if store.activeAudioSlots.count == 1, let idx = store.activeAudioSlots.first {
            return "🔊 CH \(idx + 1)"
        }
        let nums = store.activeAudioSlots.sorted().map { "\($0 + 1)" }.joined(separator: ",")
        return "🔊 CH \(nums)"
    }

    private static func formatClock(_ date: Date) -> String {
        let f = DateFormatter()
        f.dateFormat = "HH:mm:ss"
        return f.string(from: date)
    }

    private static func formatElapsed(_ sec: TimeInterval) -> String {
        let total = max(0, Int(sec))
        let h = total / 3600
        let m = (total % 3600) / 60
        let s = total % 60
        return String(format: "%02d:%02d:%02d", h, m, s)
    }
}
