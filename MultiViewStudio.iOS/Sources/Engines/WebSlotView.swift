import SwiftUI
import WebKit

struct WebSlotView: UIViewRepresentable {
    let urlString: String
    let isAudioActive: Bool
    let volumeGain: Int
    let cropEnabled: Bool
    let touchLocked: Bool
    let useDesktopUA: Bool
    let reloadToken: UUID?
    let backToken: UUID?
    let onUrlNavigated: (String) -> Void
    let onStatsUpdated: (String) -> Void

    func makeCoordinator() -> Coordinator {
        Coordinator(onUrlNavigated: onUrlNavigated, onStatsUpdated: onStatsUpdated)
    }

    func makeUIView(context: Context) -> WKWebView {
        let cfg = WKWebViewConfiguration()
        cfg.allowsInlineMediaPlayback = true
        cfg.mediaTypesRequiringUserActionForPlayback = []
        cfg.allowsAirPlayForMediaPlayback = true
        cfg.allowsPictureInPictureMediaPlayback = true
        cfg.websiteDataStore = .default()

        // Ensure window.open() navigates inside the slot cleanly instead of failing on nil return
        let popupShim = WKUserScript(
            source: "window.open = function(u) { if (u) window.location.href = u; return window; };",
            injectionTime: .atDocumentStart,
            forMainFrameOnly: false
        )
        cfg.userContentController.addUserScript(popupShim)

        let webView = WKWebView(frame: .zero, configuration: cfg)
        webView.navigationDelegate = context.coordinator
        webView.uiDelegate = context.coordinator
        webView.isOpaque = false
        webView.backgroundColor = UIColor(red: 0.03, green: 0.04, blue: 0.06, alpha: 1)
        webView.scrollView.backgroundColor = webView.backgroundColor
        webView.scrollView.contentInsetAdjustmentBehavior = .never
        webView.allowsBackForwardNavigationGestures = true

        context.coordinator.webView = webView
        context.coordinator.startPeriodicSync()
        return webView
    }

    func updateUIView(_ webView: WKWebView, context: Context) {
        let coord = context.coordinator
        coord.isAudioActive = isAudioActive
        coord.volumeGain = volumeGain
        coord.cropEnabled = cropEnabled
        coord.touchLocked = touchLocked

        let desiredUA = useDesktopUA
            ? "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15"
            : nil
        var uaChanged = false
        if webView.customUserAgent != desiredUA {
            webView.customUserAgent = desiredUA
            uaChanged = !coord.lastLoadedUrl.isEmpty
        }

        webView.scrollView.isScrollEnabled = !touchLocked && !cropEnabled
        webView.isUserInteractionEnabled = !touchLocked

        if coord.lastLoadedUrl != urlString {
            coord.lastLoadedUrl = urlString
            coord.load(urlString: urlString)
        } else if uaChanged {
            webView.reload()
        }

        if let token = reloadToken, coord.lastReloadToken != token {
            coord.lastReloadToken = token
            coord.syncLiveOrReload()
        }

        if let token = backToken, coord.lastBackToken != token {
            coord.lastBackToken = token
            if webView.canGoBack {
                webView.goBack()
            }
        }

        coord.applyAudioCropAndLock()
    }

    static func dismantleUIView(_ uiView: WKWebView, coordinator: Coordinator) {
        coordinator.stop()
        uiView.stopLoading()
        uiView.loadHTMLString("", baseURL: nil)
    }

    final class Coordinator: NSObject, WKNavigationDelegate, WKUIDelegate {
        weak var webView: WKWebView?
        let onUrlNavigated: (String) -> Void
        let onStatsUpdated: (String) -> Void

        var lastLoadedUrl: String = ""
        var lastReloadToken: UUID?
        var lastBackToken: UUID?
        var isAudioActive: Bool = false
        var volumeGain: Int = 100
        var cropEnabled: Bool = false
        var touchLocked: Bool = false
        private var timer: Timer?

        init(onUrlNavigated: @escaping (String) -> Void, onStatsUpdated: @escaping (String) -> Void) {
            self.onUrlNavigated = onUrlNavigated
            self.onStatsUpdated = onStatsUpdated
        }

        func startPeriodicSync() {
            timer?.invalidate()
            timer = Timer.scheduledTimer(withTimeInterval: 1.4, repeats: true) { [weak self] _ in
                self?.applyAudioCropAndLock()
            }
        }

        func stop() {
            timer?.invalidate()
            timer = nil
        }

        func load(urlString: String) {
            guard let webView else { return }
            let trimmed = urlString.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else {
                webView.loadHTMLString("", baseURL: nil)
                return
            }
            let normalized = (trimmed.lowercased().hasPrefix("http://") || trimmed.lowercased().hasPrefix("https://"))
                ? trimmed
                : "https://" + trimmed
            let url = URL(string: normalized) ?? normalized.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed).flatMap { URL(string: $0) }
            if let url {
                webView.load(URLRequest(url: url))
            }
        }

        func syncLiveOrReload() {
            guard let webView else { return }
            let js = """
            (() => {
              let foundLive = false;
              document.querySelectorAll('video').forEach(v => {
                if (v.readyState >= 2) foundLive = true;
                if (v.seekable && v.seekable.length > 0) {
                  const end = v.seekable.end(v.seekable.length - 1);
                  if (isFinite(end) && end - v.currentTime > 1.5) {
                    v.currentTime = Math.max(0, end - 0.5);
                    foundLive = true;
                  }
                }
                if (v.paused) v.play().catch(() => {});
              });
              return foundLive;
            })();
            """
            webView.evaluateJavaScript(js) { res, _ in
                if (res as? Bool) != true {
                    DispatchQueue.main.async { webView.reload() }
                }
            }
        }

        func applyAudioCropAndLock() {
            guard let webView else { return }
            let muted = !isAudioActive
            let vol = min(1.0, max(0.0, Double(volumeGain) / 100.0))
            let crop = cropEnabled
            let locked = touchLocked

            let js = """
            (() => {
              const muted = \(muted ? "true" : "false");
              const vol = \(String(format: "%.2f", vol));
              const crop = \(crop ? "true" : "false");
              const locked = \(locked ? "true" : "false");

              // 1. Inline playback + audio solo/mute
              let activeVid = null;
              let bestArea = 0;
              document.querySelectorAll('video, audio').forEach(m => {
                try {
                  if (m.tagName === 'VIDEO') {
                    m.setAttribute('playsinline', '');
                    m.setAttribute('webkit-playsinline', '');
                    m.playsInline = true;
                    const r = m.getBoundingClientRect();
                    const a = (r.width || m.videoWidth || 1) * (r.height || m.videoHeight || 1);
                    if (a > bestArea) { bestArea = a; activeVid = m; }
                  }
                  m.muted = muted;
                  m.volume = muted ? 0 : vol;
                } catch {}
              });

              // 2. Web UI Crop mode
              const cid = '__mv_ios_crop__';
              let cst = document.getElementById(cid);
              if (crop) {
                if (!cst) {
                  cst = document.createElement('style');
                  cst.id = cid;
                  (document.head || document.documentElement).appendChild(cst);
                }
                cst.textContent = `
                  html, body { overflow: hidden !important; background: #000 !important; margin: 0 !important; padding: 0 !important; }
                  video.__mv_target__ {
                    position: fixed !important;
                    inset: 0 !important;
                    width: 100vw !important;
                    height: 100vh !important;
                    max-width: 100vw !important;
                    max-height: 100vh !important;
                    object-fit: contain !important;
                    z-index: 2147483646 !important;
                    background: #000 !important;
                  }
                `;
                document.querySelectorAll('video.__mv_target__').forEach(v => v.classList.remove('__mv_target__'));
                if (activeVid) activeVid.classList.add('__mv_target__');
              } else if (cst) {
                cst.remove();
                document.querySelectorAll('video.__mv_target__').forEach(v => v.classList.remove('__mv_target__'));
              }

              // 3. Touch lock shield
              const lid = '__mv_ios_lock__';
              let lst = document.getElementById(lid);
              if (locked) {
                if (!lst) {
                  lst = document.createElement('style');
                  lst.id = lid;
                  (document.head || document.documentElement).appendChild(lst);
                }
                lst.textContent = 'body, body * { pointer-events: none !important; user-select: none !important; }';
              } else if (lst) {
                lst.remove();
              }

              if (activeVid && activeVid.videoWidth > 0) {
                return activeVid.videoWidth + 'x' + activeVid.videoHeight + (crop ? ' · Crop ON' : '');
              }
              return crop ? 'WebKit · Crop ON' : 'WebKit';
            })();
            """
            webView.evaluateJavaScript(js) { [weak self] res, _ in
                if let info = res as? String {
                    DispatchQueue.main.async { self?.onStatsUpdated(info) }
                }
            }
        }

        // Open target=_blank popups (e.g., SOOP stream links) inside the same slot
        func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for navigationAction: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
            if navigationAction.targetFrame == nil, let url = navigationAction.request.url {
                webView.load(URLRequest(url: url))
            }
            return nil
        }

        func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
            if let current = webView.url?.absoluteString, current != "about:blank", current != lastLoadedUrl {
                lastLoadedUrl = current
                DispatchQueue.main.async { self.onUrlNavigated(current) }
            }
            applyAudioCropAndLock()
        }
    }
}
