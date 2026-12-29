import SwiftUI

struct SlotCardView: View {
    @EnvironmentObject var store: PresetStore
    let slotIndex: Int
    let onConfigure: () -> Void

    @State private var statusPill: String = "IDLE"
    @State private var statsText: String = "대기 중"
    @State private var isAlert: Bool = false
    @State private var localPaused: Bool = false

    private var config: SlotConfig {
        guard store.currentPreset.slots.indices.contains(slotIndex) else {
            return SlotConfig(index: slotIndex, name: "CH \(slotIndex + 1)")
        }
        return store.currentPreset.slots[slotIndex]
    }

    private var palette: AppPalette { AppPalette.forTheme(dark: store.settings.isDarkTheme) }
    private var isAudioActive: Bool { store.activeAudioSlots.contains(slotIndex) }
    private var isSleeping: Bool { store.sleepingSlots.contains(slotIndex) }
    private var isMaximized: Bool { store.maximizedSlotIndex == slotIndex }
    private var isCompactTile: Bool { store.layout == .grid3x3 || (store.layout == .top2Bottom5 && slotIndex >= 2) }

    var body: some View {
        VStack(spacing: 0) {
            if !store.settings.cleanView {
                headerBar
            }

            ZStack(alignment: .topLeading) {
                mediaViewport

                if store.settings.touchLock {
                    // Transparent native touch shield blocks taps, double-taps, swipes, and web gestures
                    Color.clear
                        .contentShape(Rectangle())
                        .onTapGesture { }
                }

                if store.settings.cleanView {
                    Text("[\(slotIndex + 1)] \(config.name)")
                        .font(.system(size: 10, weight: .bold))
                        .foregroundColor(.white)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(Color.black.opacity(0.55))
                        .cornerRadius(4)
                        .padding(5)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .clipped()

            if store.settings.showStatsOverlay {
                statsBar
            }

            if config.kind == .local && !isSleeping && !config.url.isEmpty {
                localMiniBar
            }
        }
        .background(palette.slotBg)
        .clipShape(RoundedRectangle(cornerRadius: 6))
        .overlay(
            RoundedRectangle(cornerRadius: 6)
                .stroke(borderColor, lineWidth: isAudioActive || isAlert ? 2.2 : 1.2)
        )
        .onChange(of: config.kind) { _ in
            isAlert = false
            localPaused = false
        }
        .onChange(of: config.url) { _ in
            isAlert = false
            localPaused = false
        }
        .onChange(of: store.currentPresetIndex) { _ in
            isAlert = false
            localPaused = false
        }
    }

    private var borderColor: Color {
        if isAlert { return palette.danger }
        if isAudioActive { return palette.audioActive }
        return palette.border
    }

    private var headerBar: some View {
        HStack(spacing: 4) {
            // Slot number button -> tap for audio solo, long-press for multi-listen
            Text("\(slotIndex + 1)")
                .font(.system(size: 11, weight: .bold))
                .foregroundColor(isAudioActive ? .white : palette.textPrimary)
                .frame(width: 22, height: 22)
                .background(isAudioActive ? palette.audioActive : palette.buttonBg)
                .cornerRadius(4)
                .onTapGesture { store.toggleAudio(slotIndex: slotIndex, multi: false) }
                .onLongPressGesture { store.toggleAudio(slotIndex: slotIndex, multi: true) }

            Text(config.platformLabel)
                .font(.system(size: 9.5, weight: .bold))
                .foregroundColor(.white)
                .padding(.horizontal, 5)
                .padding(.vertical, 2)
                .background(config.badgeColor)
                .cornerRadius(4)

            Text(config.name)
                .font(.system(size: 11, weight: .semibold))
                .foregroundColor(palette.textPrimary)
                .lineLimit(1)
                .truncationMode(.tail)

            Spacer(minLength: 2)

            if config.kind == .web && !isCompactTile {
                miniBtn("◀") { store.goBackWeb(slotIndex) }
            }

            miniBtn(isAudioActive ? "🔊" : "🔇", active: isAudioActive, activeColor: palette.audioActive) {
                store.toggleAudio(slotIndex: slotIndex, multi: false)
            }

            if config.kind == .web {
                miniBtn("✂", active: config.webCropEnabled) {
                    store.toggleCrop(slotIndex: slotIndex)
                }
            }

            miniBtn(isSleeping ? "▶" : "⏸", active: isSleeping) {
                store.toggleSleep(slotIndex: slotIndex)
            }

            if !isCompactTile {
                miniBtn("↻") { store.syncSlot(slotIndex) }
            }

            miniBtn("⚙") { onConfigure() }

            miniBtn(isMaximized ? "↙" : "⛶", active: isMaximized) {
                store.maximizedSlotIndex = isMaximized ? nil : slotIndex
            }
        }
        .padding(.horizontal, 5)
        .padding(.vertical, 4)
        .background(palette.slotHeaderBg)
    }

    @ViewBuilder
    private var mediaViewport: some View {
        if isSleeping {
            placeholderView(
                icon: "moon.zzz.fill",
                title: store.t("절전 모드 (RAM 절약)", "Sleep Mode (RAM Saved)"),
                sub: store.t("▶ 버튼을 눌러 재개", "Tap ▶ to resume")
            )
            .onAppear { statusPill = "SLEEP"; statsText = store.t("절전 중", "Sleeping"); isAlert = false }
        } else if config.kind == .empty || config.url.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            placeholderView(
                icon: "plus.tv",
                title: store.t("소스를 설정하세요", "Configure Source"),
                sub: store.t("탭하거나 ⚙ 버튼으로 웹·SRT·RTMP·HLS·로컬 연결", "Tap or use ⚙ for Web, SRT, RTMP, HLS, or Local")
            )
            .onTapGesture {
                if !store.settings.touchLock { onConfigure() }
            }
            .onAppear { statusPill = "IDLE"; statsText = store.t("대기 중", "Idle"); isAlert = false }
        } else if config.kind == .omt || config.kind == .ndi {
            placeholderView(
                icon: "desktopcomputer",
                title: "\(config.platformLabel) (Desktop)",
                sub: store.t("iOS에서는 Web · SRT · RTMP · HLS · 로컬 영상을 지원합니다", "iOS supports Web, SRT, RTMP, HLS & Local Video")
            )
            .onTapGesture {
                if !store.settings.touchLock { onConfigure() }
            }
            .onAppear { statusPill = config.platformLabel; statsText = "Desktop only"; isAlert = false }
        } else if config.kind == .web {
            WebSlotView(
                urlString: config.url,
                isAudioActive: isAudioActive,
                volumeGain: config.volumeGain,
                cropEnabled: config.webCropEnabled,
                touchLocked: store.settings.touchLock,
                useDesktopUA: config.useDesktopUserAgent,
                reloadToken: store.reloadTokens[slotIndex],
                backToken: store.backTokens[slotIndex],
                onUrlNavigated: { newUrl in
                    store.updateSlotUrl(slotIndex: slotIndex, url: newUrl)
                },
                onStatsUpdated: { info in
                    statusPill = "● LIVE"
                    statsText = "\(config.platformLabel) | \(info)"
                    isAlert = false
                }
            )
        } else if config.kind == .hls || (config.kind == .local && isAvPlayerFriendly(config.url)) {
            LocalAvSlotView(
                urlString: config.url,
                isLocalFile: config.kind == .local,
                isAudioActive: isAudioActive,
                volumeGain: config.volumeGain,
                loopEnabled: config.localLoop,
                playbackSpeed: config.localSpeed,
                isPaused: config.kind == .local ? localPaused : false,
                autoReconnectSec: store.settings.autoReconnectSeconds,
                reloadToken: store.reloadTokens[slotIndex],
                onStatusChanged: { pill, info, alert in
                    statusPill = pill
                    statsText = info
                    isAlert = alert
                }
            )
            .onTapGesture(count: 2) {
                if !store.settings.touchLock {
                    store.maximizedSlotIndex = isMaximized ? nil : slotIndex
                }
            }
        } else {
            // SRT / RTMP / RTSP / MKV / TS via MobileVLCKit (VideoToolbox)
            VlcSlotView(
                config: config,
                isAudioActive: isAudioActive,
                autoReconnectSec: store.settings.autoReconnectSeconds,
                isPaused: config.kind == .local ? localPaused : false,
                reloadToken: store.reloadTokens[slotIndex],
                onStatusChanged: { pill, info, alert in
                    statusPill = pill
                    statsText = info
                    isAlert = alert
                }
            )
            .onTapGesture(count: 2) {
                if !store.settings.touchLock {
                    store.maximizedSlotIndex = isMaximized ? nil : slotIndex
                }
            }
        }
    }

    private func isAvPlayerFriendly(_ path: String) -> Bool {
        let lower = path.lowercased()
        return lower.hasSuffix(".mp4") || lower.hasSuffix(".mov") || lower.hasSuffix(".m4v") || lower.hasSuffix(".m3u8")
    }

    private var statsBar: some View {
        HStack(spacing: 6) {
            Text(statusPill)
                .font(.system(size: 9, weight: .bold))
                .foregroundColor(.white)
                .padding(.horizontal, 5)
                .padding(.vertical, 1)
                .background(isAlert ? palette.danger : Color(hex: "#334155"))
                .cornerRadius(3)

            Spacer()

            Text(statsText)
                .font(.system(size: 9.5, design: .monospaced))
                .foregroundColor(palette.textMuted)
                .lineLimit(1)
                .truncationMode(.middle)
        }
        .padding(.horizontal, 6)
        .padding(.vertical, 2)
        .background(palette.topbarBg.opacity(0.95))
    }

    private var localMiniBar: some View {
        HStack(spacing: 6) {
            miniBtn(localPaused ? "▶" : "⏸") { localPaused.toggle() }
            miniBtn(config.localLoop ? "🔁 ON" : "🔁", active: config.localLoop) {
                var u = config
                u.localLoop.toggle()
                store.updateSlotInPlace(u)
            }
            miniBtn(String(format: "%.1fx", config.localSpeed)) {
                let steps = [0.5, 1.0, 1.5, 2.0]
                let cur = steps.firstIndex(where: { abs($0 - config.localSpeed) < 0.05 }) ?? 1
                var u = config
                u.localSpeed = steps[(cur + 1) % steps.count]
                store.updateSlotInPlace(u)
            }
            Spacer()
            Text(URL(fileURLWithPath: config.url).lastPathComponent)
                .font(.system(size: 9.5, design: .monospaced))
                .foregroundColor(palette.textMuted)
                .lineLimit(1)
        }
        .padding(.horizontal, 6)
        .padding(.vertical, 3)
        .background(palette.slotHeaderBg)
    }

    private func placeholderView(icon: String, title: String, sub: String) -> some View {
        VStack(spacing: 6) {
            Image(systemName: icon)
                .font(.system(size: isCompactTile ? 18 : 24))
                .foregroundColor(palette.textMuted)
            Text(title)
                .font(.system(size: isCompactTile ? 11 : 13, weight: .semibold))
                .foregroundColor(palette.textPrimary)
                .multilineTextAlignment(.center)
            if !isCompactTile {
                Text(sub)
                    .font(.system(size: 10.5))
                    .foregroundColor(palette.textMuted)
                    .multilineTextAlignment(.center)
                    .padding(.horizontal, 12)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(hex: "#080C14"))
    }

    private func miniBtn(_ label: String, active: Bool = false, activeColor: Color? = nil, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(label)
                .font(.system(size: 10, weight: active ? .bold : .medium))
                .foregroundColor(active ? .white : palette.textPrimary)
                .padding(.horizontal, 5)
                .padding(.vertical, 3)
                .background(active ? (activeColor ?? palette.accent) : palette.buttonBg)
                .cornerRadius(4)
        }
        .buttonStyle(.plain)
    }
}
