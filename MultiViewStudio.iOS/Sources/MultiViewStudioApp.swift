import SwiftUI
import AVFoundation

@main
struct MultiViewStudioApp: App {
    @StateObject private var store = PresetStore()

    init() {
        configureAudioSession()
    }

    var body: some Scene {
        WindowGroup {
            MainView()
                .environmentObject(store)
                .preferredColorScheme(store.settings.isDarkTheme ? .dark : .light)
                .onAppear {
                    UIApplication.shared.isIdleTimerDisabled = store.settings.keepScreenAwake
                }
                .onChange(of: store.settings.keepScreenAwake) { awake in
                    UIApplication.shared.isIdleTimerDisabled = awake
                }
        }
    }

    private func configureAudioSession() {
        do {
            let session = AVAudioSession.sharedInstance()
            // Allow multiple inline video slots without pausing each other; solo controls actual audio output
            try session.setCategory(.playback, mode: .default, options: [.mixWithOthers])
            try session.setActive(true)
        } catch {
            // Non-fatal on simulator or restricted audio route
        }
    }
}
