import SwiftUI
import UniformTypeIdentifiers

struct SettingsSheet: View {
    @EnvironmentObject var store: PresetStore
    @Environment(\.dismiss) private var dismiss

    @State private var newPresetName: String = ""
    @State private var renamePresetText: String = ""
    @State private var showJsonImporter: Bool = false
    @State private var exportedFileUrl: URL? = nil

    var body: some View {
        NavigationStack {
            Form {
                Section(store.t("화면 및 동작", "Display & Behavior")) {
                    Picker(store.t("언어 / Language", "Language"), selection: $store.settings.language) {
                        Text("한국어").tag("ko")
                        Text("English").tag("en")
                    }
                    Toggle(store.t("다크 테마", "Dark Theme"), isOn: $store.settings.isDarkTheme)
                    Toggle(store.t("상단 시계 & 경과 타이머 표시", "Show Clock & On-Air Timer"), isOn: $store.settings.showClock)
                    Toggle(store.t("모니터링 중 화면 자동 꺼짐 방지", "Keep Screen Awake"), isOn: $store.settings.keepScreenAwake)
                    Stepper(
                        store.t("자동 재연결 간격: \(store.settings.autoReconnectSeconds)초", "Auto-Reconnect: \(store.settings.autoReconnectSeconds)s"),
                        value: $store.settings.autoReconnectSeconds,
                        in: 0...30
                    )
                }

                Section(store.t("프리셋 관리 & 데스크톱 JSON 호환", "Presets & Desktop JSON Sync")) {
                    HStack {
                        TextField(store.t("새 프리셋 이름", "New Preset Name"), text: $newPresetName)
                        Button(store.t("추가", "Add")) {
                            store.addPreset(name: newPresetName)
                            newPresetName = ""
                        }
                        .buttonStyle(.borderedProminent)
                    }

                    HStack {
                        TextField(store.t("현재 프리셋 이름 변경", "Rename Current Preset"), text: $renamePresetText)
                        Button(store.t("변경", "Rename")) {
                            store.renameCurrentPreset(to: renamePresetText)
                            exportedFileUrl = store.exportCurrentPresetJson()
                        }
                        .buttonStyle(.bordered)
                    }

                    Button {
                        store.duplicateCurrentPreset()
                        renamePresetText = store.currentPreset.name
                        exportedFileUrl = store.exportCurrentPresetJson()
                    } label: {
                        Label(store.t("현재 프리셋 복제", "Duplicate Current Preset"), systemImage: "plus.square.on.square")
                    }

                    Button {
                        showJsonImporter = true
                    } label: {
                        Label(store.t("Windows/macOS 프리셋 JSON 불러오기", "Import Desktop Preset JSON"), systemImage: "square.and.arrow.down")
                    }

                    if let shareUrl = exportedFileUrl {
                        ShareLink(item: shareUrl) {
                            Label(store.t("현재 프리셋 JSON 공유/내보내기", "Share Current Preset JSON"), systemImage: "square.and.arrow.up")
                        }
                    }

                    if store.presets.count > 1 {
                        Button(role: .destructive) {
                            store.deleteCurrentPreset()
                        } label: {
                            Label(store.t("현재 프리셋 삭제", "Delete Current Preset"), systemImage: "trash")
                        }
                    }
                }

                Section(store.t("웹 세션 및 개인정보", "Web Sessions & Privacy")) {
                    Button(role: .destructive) {
                        store.clearAllWebSessions()
                    } label: {
                        Label(store.t("모든 웹 로그인 세션·쿠키 삭제", "Clear All Web Cookies & Sessions"), systemImage: "xmark.shield")
                    }
                }

                Section(store.t("사용 팁", "Quick Tips")) {
                    Text(store.t(
                        "• 슬롯 번호(1~9) 탭: 오디오 솔로 / 길게 누르기: 동시 청취\n• 경과 타이머(⏱) 탭: 시작·일시정지 / 길게 누르기: 00:00:00 리셋\n• iOS 메모리 절약을 위해 안 보는 웹 슬롯은 ⏸ 절전 모드를 권장합니다.",
                        "• Tap slot number: Audio Solo / Long-press: Multi-listen\n• Tap timer (⏱): Start/Pause / Long-press: Reset\n• Use ⏸ Sleep on unused web slots to save iOS memory."
                    ))
                    .font(.caption)
                    .foregroundColor(.secondary)
                }
            }
            .navigationTitle(store.t("환경 설정", "Settings"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button(store.t("완료", "Done")) {
                        store.saveAll()
                        dismiss()
                    }
                    .bold()
                }
            }
            .onAppear {
                renamePresetText = store.currentPreset.name
                exportedFileUrl = store.exportCurrentPresetJson()
            }
            .onChange(of: store.currentPresetIndex) { _ in
                renamePresetText = store.currentPreset.name
                exportedFileUrl = store.exportCurrentPresetJson()
            }
            .onChange(of: store.settings) { _ in
                store.saveAll()
            }
            .fileImporter(
                isPresented: $showJsonImporter,
                allowedContentTypes: [.json],
                allowsMultipleSelection: false
            ) { result in
                if case .success(let urls) = result, let url = urls.first {
                    if store.importDesktopPresetJson(from: url) {
                        renamePresetText = store.currentPreset.name
                        exportedFileUrl = store.exportCurrentPresetJson()
                    }
                }
            }
        }
    }
}
