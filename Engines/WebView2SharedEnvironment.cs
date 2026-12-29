using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MultiViewStudio.Services;

namespace MultiViewStudio.Engines;

public static class WebView2SharedEnvironment
{
    private static readonly SemaphoreSlim InitLock = new(1, 1);
    private static readonly object CoresLock = new();
    private static readonly HashSet<CoreWebView2> ActiveCores = new();
    private static CoreWebView2Environment? _env;

    public static void ApplySecuritySettings(CoreWebView2 core)
    {
        lock (CoresLock) { ActiveCores.Add(core); }
        try
        {
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
        }
        catch { }
    }

    public static void UnregisterCore(CoreWebView2? core)
    {
        if (core == null) return;
        lock (CoresLock) { ActiveCores.Remove(core); }
    }

    public static async Task EnsureInitializedAsync(WebView2 webView, bool preferEmbedded, bool inPrivate)
    {
        var env = await GetOrCreateAsync(preferEmbedded);
        if (inPrivate)
        {
            var opts = env.CreateCoreWebView2ControllerOptions();
            opts.IsInPrivateModeEnabled = true;
            await webView.EnsureCoreWebView2Async(env, opts);
        }
        else
        {
            await webView.EnsureCoreWebView2Async(env);
        }
    }

    public static async Task<bool> ClearAllWebSessionDataAsync()
    {
        CoreWebView2[] snapshot;
        lock (CoresLock) { snapshot = ActiveCores.ToArray(); }

        // Prefer a live non-InPrivate profile so persistent cookies/tokens are always cleared
        CoreWebView2? fallbackCore = null;
        foreach (var core in snapshot)
        {
            try
            {
                var profile = core.Profile;
                if (profile == null) continue;
                if (!profile.IsInPrivateModeEnabled)
                {
                    await profile.ClearBrowsingDataAsync(
                        CoreWebView2BrowsingDataKinds.Cookies |
                        CoreWebView2BrowsingDataKinds.LocalStorage |
                        CoreWebView2BrowsingDataKinds.IndexedDb |
                        CoreWebView2BrowsingDataKinds.PasswordAutosave |
                        CoreWebView2BrowsingDataKinds.GeneralAutofill |
                        CoreWebView2BrowsingDataKinds.CacheStorage);
                    return true;
                }
                fallbackCore ??= core;
            }
            catch
            {
                lock (CoresLock) { ActiveCores.Remove(core); }
            }
        }

        if (fallbackCore != null)
        {
            try
            {
                await fallbackCore.Profile.ClearBrowsingDataAsync(
                    CoreWebView2BrowsingDataKinds.Cookies |
                    CoreWebView2BrowsingDataKinds.LocalStorage |
                    CoreWebView2BrowsingDataKinds.IndexedDb |
                    CoreWebView2BrowsingDataKinds.PasswordAutosave |
                    CoreWebView2BrowsingDataKinds.GeneralAutofill |
                    CoreWebView2BrowsingDataKinds.CacheStorage);
                return true;
            }
            catch { }
        }
        return false;
    }

    public static async Task<CoreWebView2Environment> GetOrCreateAsync(bool preferEmbedded)
    {
        if (_env != null) return _env;

        await InitLock.WaitAsync();
        try
        {
            if (_env != null) return _env;

            string? runtimeDir = EmbeddedRuntimeExtractor.GetExtractedWebView2ExecutableFolder();
            if (runtimeDir == null && preferEmbedded)
            {
                runtimeDir = await EmbeddedRuntimeExtractor.EnsureWebView2RuntimeAsync(true);
            }

            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments =
                    "--autoplay-policy=no-user-gesture-required " +
                    "--disable-features=PreloadMediaEngagementData " +
                    "--disable-background-timer-throttling " +
                    "--disable-renderer-backgrounding " +
                    "--disable-backgrounding-occluded-windows"
            };

            try
            {
                _env = await CoreWebView2Environment.CreateAsync(
                    runtimeDir,
                    EmbeddedRuntimeExtractor.WebView2UserDataDir,
                    options);
            }
            catch when (runtimeDir != null)
            {
                // Corrupt/incomplete extracted fixed runtime -> invalidate marker & fallback to system Evergreen WebView2
                EmbeddedRuntimeExtractor.InvalidateExtractedRuntimeMarker();
                _env = await CoreWebView2Environment.CreateAsync(
                    null,
                    EmbeddedRuntimeExtractor.WebView2UserDataDir,
                    options);
            }
            return _env;
        }
        finally
        {
            InitLock.Release();
        }
    }

    public static async Task InstallShortcutInterceptorAsync(CoreWebView2 core)
    {
        const string script = """
            (() => {
              if (window.__mvShortcutHooked) return;
              window.__mvShortcutHooked = true;

              function isEditableTarget(el) {
                if (!el) return false;
                const tag = el.tagName;
                if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return true;
                if (el.isContentEditable) return true;
                if (el.getAttribute && el.getAttribute('role') === 'textbox') return true;
                return false;
              }

              function matchShortcut(e) {
                if (e.ctrlKey || e.altKey || e.metaKey) return null;
                if (isEditableTarget(document.activeElement) || isEditableTarget(e.target)) return null;

                const code = e.code || '';
                if (/^Digit[1-9]$/.test(code)) {
                  const num = parseInt(code.slice(5), 10);
                  return { type: 'mv_shortcut', action: e.shiftKey ? 'multi' : 'solo', index: num - 1 };
                }
                if (/^Numpad[1-9]$/.test(code)) {
                  const num = parseInt(code.slice(6), 10);
                  return { type: 'mv_shortcut', action: e.shiftKey ? 'multi' : 'solo', index: num - 1 };
                }
                if (!e.shiftKey && code === 'KeyM') return { type: 'mv_shortcut', action: 'mute' };
                if (!e.shiftKey && code === 'KeyH') return { type: 'mv_shortcut', action: 'clean' };
                if (!e.shiftKey && code === 'Tab') return { type: 'mv_shortcut', action: 'tab_maximize' };
                if (code === 'F9') return { type: 'mv_shortcut', action: 'stats' };
                if (code === 'F10') return { type: 'mv_shortcut', action: 'hover_lock' };
                if (code === 'F11') return { type: 'mv_shortcut', action: 'fullscreen' };
                if (code === 'F12') return { type: 'mv_shortcut', action: 'snapshot' };
                if (code === 'Escape') return { type: 'mv_shortcut', action: 'escape' };
                return null;
              }

              // Report slot targeting when user clicks/focuses inside a web slot (unless hover/click locked)
              window.addEventListener('pointerdown', () => {
                if (window.__mvHoverLocked) return;
                try {
                  if (window.chrome && window.chrome.webview) {
                    window.chrome.webview.postMessage(JSON.stringify({ type: 'mv_slot_focus' }));
                  }
                } catch {}
              }, true);

              // Block all mouse hover, click, contextmenu, and wheel events when F10 Hover/Click Lock is active
              const blockMouseIfLocked = (e) => {
                if (!window.__mvHoverLocked) return;
                e.preventDefault();
                e.stopImmediatePropagation();
                e.stopPropagation();
              };
              ['click', 'dblclick', 'auxclick', 'mousedown', 'mouseup', 'pointerdown', 'pointerup', 'pointermove', 'mousemove', 'mouseover', 'mouseenter', 'contextmenu', 'wheel', 'touchstart'].forEach(ev => {
                window.addEventListener(ev, blockMouseIfLocked, { capture: true, passive: false });
              });

              window.addEventListener('keydown', (e) => {
                if (!window.chrome || !window.chrome.webview) return;
                const msg = matchShortcut(e);
                if (!msg) return;
                e.preventDefault();
                e.stopImmediatePropagation();
                e.stopPropagation();
                try {
                  window.chrome.webview.postMessage(JSON.stringify(msg));
                } catch {}
              }, true);

              window.addEventListener('keypress', (e) => {
                if (window.chrome && window.chrome.webview && matchShortcut(e)) {
                  e.preventDefault();
                  e.stopImmediatePropagation();
                  e.stopPropagation();
                }
              }, true);

              window.addEventListener('keyup', (e) => {
                if (window.chrome && window.chrome.webview && matchShortcut(e)) {
                  e.preventDefault();
                  e.stopImmediatePropagation();
                  e.stopPropagation();
                }
              }, true);
            })();
            """;

        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(script); } catch { }
    }

    public static async Task ApplyCropAndGainAsync(WebView2 webView, bool cropEnabled, int gainPercent)
    {
        if (webView.CoreWebView2 == null) return;

        double gain = Math.Clamp(gainPercent, 0, 200) / 100.0;
        string script = $$"""
            (() => {
              const cropOn = {{(cropEnabled ? "true" : "false")}};
              const gainVal = {{gain.ToString(System.Globalization.CultureInfo.InvariantCulture)}};

              // 1. Web UI Crop Mode: isolate main <video> to fill viewport (with SPA MutationObserver)
              const styleId = '__mv_crop_style__';
              let styleEl = document.getElementById(styleId);
              const markBestVideo = () => {
                let bestVideo = null;
                let bestArea = 0;
                document.querySelectorAll('video').forEach(v => {
                  v.classList.remove('__mv_target_video__');
                  const r = v.getBoundingClientRect();
                  const area = (r.width || v.videoWidth || 1) * (r.height || v.videoHeight || 1);
                  if (area > bestArea) { bestArea = area; bestVideo = v; }
                });
                if (bestVideo) bestVideo.classList.add('__mv_target_video__');
                return bestVideo;
              };
              if (cropOn) {
                if (!styleEl) {
                  styleEl = document.createElement('style');
                  styleEl.id = styleId;
                  (document.head || document.documentElement).appendChild(styleEl);
                }
                styleEl.textContent = `
                  html, body { overflow: hidden !important; background: #000 !important; margin: 0 !important; padding: 0 !important; }
                  video.__mv_target_video__ {
                    position: fixed !important;
                    inset: 0 !important;
                    width: 100vw !important;
                    height: 100vh !important;
                    max-width: 100vw !important;
                    max-height: 100vh !important;
                    object-fit: contain !important;
                    z-index: 2147483647 !important;
                    background: #000 !important;
                  }
                `;
                markBestVideo();
                if (!window.__mvCropObs && document.body) {
                  window.__mvCropObs = new MutationObserver(() => {
                    if (document.getElementById(styleId) && !document.querySelector('video.__mv_target_video__')) {
                      markBestVideo();
                    }
                  });
                  window.__mvCropObs.observe(document.body, { childList: true, subtree: true });
                }
              } else {
                if (window.__mvCropObs) { try { window.__mvCropObs.disconnect(); } catch {} window.__mvCropObs = null; }
                if (styleEl) styleEl.remove();
                document.querySelectorAll('video.__mv_target_video__').forEach(v => v.classList.remove('__mv_target_video__'));
              }

              // 2. Apply volume safely to active media without force-unmuting idle hover previews/ads
              const targetVol = Math.min(1.0, Math.max(0.0, gainVal));
              document.querySelectorAll('video, audio').forEach(m => {
                try {
                  m.volume = targetVol;
                } catch {}
              });
            })();
            """;

        try { await webView.CoreWebView2.ExecuteScriptAsync(script); } catch { }
    }

    public static async Task ApplyHoverLockAsync(WebView2 webView, bool locked)
    {
        if (webView.CoreWebView2 == null) return;
        string script = $$"""
            (() => {
              const locked = {{(locked ? "true" : "false")}};
              window.__mvHoverLocked = locked;
              const styleId = '__mv_hover_lock_style__';
              const shieldId = '__mv_hover_lock_shield__';
              let styleEl = document.getElementById(styleId);
              let shieldEl = document.getElementById(shieldId);
              if (locked) {
                if (!styleEl) {
                  styleEl = document.createElement('style');
                  styleEl.id = styleId;
                  (document.head || document.documentElement).appendChild(styleEl);
                }
                styleEl.textContent = `
                  body, body * {
                    pointer-events: none !important;
                  }
                  #__mv_hover_lock_shield__ {
                    position: fixed !important;
                    inset: 0 !important;
                    width: 100vw !important;
                    height: 100vh !important;
                    z-index: 2147483647 !important;
                    background: transparent !important;
                    pointer-events: all !important;
                    cursor: default !important;
                    user-select: none !important;
                  }
                `;
                if (!shieldEl) {
                  shieldEl = document.createElement('div');
                  shieldEl.id = shieldId;
                  document.documentElement.appendChild(shieldEl);
                }
              } else {
                if (styleEl) styleEl.remove();
                if (shieldEl) shieldEl.remove();
              }
            })();
            """;
        try { await webView.CoreWebView2.ExecuteScriptAsync(script); } catch { }
    }

    public static async Task SyncLiveAsync(WebView2 webView)
    {
        if (webView.CoreWebView2 == null) return;
        const string js = """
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
            """;
        try
        {
            var res = await webView.CoreWebView2.ExecuteScriptAsync(js);
            if (res != "true") webView.CoreWebView2.Reload();
        }
        catch { }
    }
}
