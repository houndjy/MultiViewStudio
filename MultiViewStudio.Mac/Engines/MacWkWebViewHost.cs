using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

namespace MultiViewStudio.Mac.Engines;

/// <summary>
/// Hosts a native macOS WKWebView inside an Avalonia NativeControlHost using Objective-C runtime P/Invoke.
/// Supports web streaming (YouTube, SOOP, Twitch, Kick, X, Facebook) and local HTML5 VideoToolbox playback.
/// </summary>
public sealed class MacWkWebViewHost : NativeControlHost
{
    private const string ObjCLib = "/usr/lib/libobjc.A.dylib";
    private const string WebKitPath = "/System/Library/Frameworks/WebKit.framework/WebKit";

    [DllImport(ObjCLib)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjCLib)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern IntPtr SendPtr(IntPtr receiver, IntPtr selector);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern IntPtr SendPtr(IntPtr receiver, IntPtr selector, IntPtr arg1);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern IntPtr SendPtr(IntPtr receiver, IntPtr selector, IntPtr arg1, IntPtr arg2);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern IntPtr SendPtr(IntPtr receiver, IntPtr selector, IntPtr arg1, IntPtr arg2, IntPtr arg3);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern IntPtr SendPtrString(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string arg1);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern void SendVoidULong(IntPtr receiver, IntPtr selector, ulong arg1);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern void SendVoidPtr(IntPtr receiver, IntPtr selector, IntPtr arg1);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern void SendVoidPtrPtr(IntPtr receiver, IntPtr selector, IntPtr arg1, IntPtr arg2);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern IntPtr SendInitRectConfig(IntPtr receiver, IntPtr selector, CGRect frame, IntPtr config);
    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")] private static extern IntPtr SendInitUserScript(IntPtr receiver, IntPtr selector, IntPtr source, long injectionTime, [MarshalAs(UnmanagedType.I1)] bool forMainFrameOnly);

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect { public double X, Y, Width, Height; }

    private static bool _webKitLoaded;
    private IntPtr _wkWebView;
    private string? _pendingUrl;
    private string? _pendingLocalFile;
    private bool _pendingLocalLoop = true;
    private double _pendingLocalSpeed = 1.0;
    private string? _tempLocalHtml;
    private bool _isMuted = true;
    private int _gain = 100;
    private bool _cropEnabled;
    private bool _hoverLocked;

    public static void ClearAllWebsiteData()
    {
        if (!OperatingSystem.IsMacOS()) return;
        EnsureWebKitLoaded();
        try
        {
            var storeCls = objc_getClass("WKWebsiteDataStore");
            var defStore = SendPtr(storeCls, sel_registerName("defaultDataStore"));
            var allTypes = SendPtr(storeCls, sel_registerName("allWebsiteDataTypes"));
            var dateCls = objc_getClass("NSDate");
            var epoch = SendPtr(dateCls, sel_registerName("distantPast"));
            SendPtr(defStore, sel_registerName("removeDataOfTypes:modifiedSince:completionHandler:"), allTypes, epoch, IntPtr.Zero);
        }
        catch { }
    }

    private static void EnsureWebKitLoaded()
    {
        if (_webKitLoaded || !OperatingSystem.IsMacOS()) return;
        NativeLibrary.TryLoad(WebKitPath, out _);
        _webKitLoaded = true;
    }

    private static IntPtr CreateNSString(string text)
    {
        var cls = objc_getClass("NSString");
        return SendPtrString(cls, sel_registerName("stringWithUTF8String:"), text);
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (!OperatingSystem.IsMacOS())
            return base.CreateNativeControlCore(parent);

        EnsureWebKitLoaded();

        try
        {
            var cfgCls = objc_getClass("WKWebViewConfiguration");
            var cfg = SendPtr(SendPtr(cfgCls, sel_registerName("alloc")), sel_registerName("init"));
            // Allow autoplay without user gesture (WKAudiovisualMediaTypeNone = 0)
            SendVoidULong(cfg, sel_registerName("setMediaTypesRequiringUserActionForPlayback:"), 0);

            // Inject startup script: prevent SOOP popups + block YouTube 1~9 shortcuts
            var ucc = SendPtr(cfg, sel_registerName("userContentController"));
            const string initJs = """
                (() => {
                  window.open = function(url) { if (url) window.location.href = url; return window; };
                  document.addEventListener('click', (e) => {
                    const a = e.target && e.target.closest ? e.target.closest('a[target="_blank"]') : null;
                    if (a && a.href) { e.preventDefault(); window.location.href = a.href; }
                  }, true);
                  function isEditable(el) {
                    if (!el) return false;
                    const t = el.tagName;
                    return t === 'INPUT' || t === 'TEXTAREA' || t === 'SELECT' || el.isContentEditable;
                  }
                  const blockMouse = (e) => {
                    if (!window.__mvHoverLocked) return;
                    e.preventDefault();
                    e.stopImmediatePropagation();
                    e.stopPropagation();
                  };
                  ['click','dblclick','auxclick','mousedown','mouseup','pointerdown','pointerup','pointermove','mousemove','mouseover','mouseenter','contextmenu','wheel','touchstart'].forEach(ev => {
                    window.addEventListener(ev, blockMouse, { capture: true, passive: false });
                  });
                  window.addEventListener('keydown', (e) => {
                    if (e.ctrlKey || e.altKey || e.metaKey) return;
                    if (isEditable(document.activeElement) || isEditable(e.target)) return;
                    const c = e.code || '';
                    if (/^(Digit|Numpad)[1-9]$/.test(c) || c === 'KeyM' || c === 'KeyH' || c === 'F9' || c === 'F10' || c === 'F11' || c === 'Tab') {
                      e.preventDefault();
                      e.stopImmediatePropagation();
                    }
                  }, true);
                })();
                """;
            var scriptCls = objc_getClass("WKUserScript");
            var scriptObj = SendInitUserScript(
                SendPtr(scriptCls, sel_registerName("alloc")),
                sel_registerName("initWithSource:injectionTime:forMainFrameOnly:"),
                CreateNSString(initJs), 0, false);
            SendVoidPtr(ucc, sel_registerName("addUserScript:"), scriptObj);
            // Release +1 owned Objective-C objects after WKWebViewConfiguration retains them
            SendPtr(scriptObj, sel_registerName("release"));

            var wvCls = objc_getClass("WKWebView");
            var frame = new CGRect { X = 0, Y = 0, Width = 320, Height = 180 };
            _wkWebView = SendInitRectConfig(
                SendPtr(wvCls, sel_registerName("alloc")),
                sel_registerName("initWithFrame:configuration:"),
                frame, cfg);
            SendPtr(cfg, sel_registerName("release"));

            if (!string.IsNullOrWhiteSpace(_pendingLocalFile))
                LoadLocalVideoInternal(_pendingLocalFile, _pendingLocalLoop, _pendingLocalSpeed);
            else if (!string.IsNullOrWhiteSpace(_pendingUrl))
                NavigateInternal(_pendingUrl);

            return new PlatformHandle(_wkWebView, "NSView");
        }
        catch
        {
            return base.CreateNativeControlCore(parent);
        }
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        var wv = _wkWebView;
        _wkWebView = IntPtr.Zero;
        if (wv != IntPtr.Zero && OperatingSystem.IsMacOS())
        {
            try { SendPtr(wv, sel_registerName("stopLoading")); } catch { }
            try { SendPtr(wv, sel_registerName("release")); } catch { }
        }
        CleanupTempLocalHtml();
        base.DestroyNativeControlCore(control);
    }

    public void Navigate(string url)
    {
        _pendingLocalFile = null;
        _pendingUrl = url;
        if (_wkWebView != IntPtr.Zero && OperatingSystem.IsMacOS())
            NavigateInternal(url);
    }

    public void LoadLocalVideo(string filePath, bool loop = true, double speed = 1.0)
    {
        _pendingUrl = null;
        _pendingLocalFile = filePath;
        _pendingLocalLoop = loop;
        _pendingLocalSpeed = speed > 0 ? speed : 1.0;
        if (_wkWebView != IntPtr.Zero && OperatingSystem.IsMacOS())
            LoadLocalVideoInternal(filePath, _pendingLocalLoop, _pendingLocalSpeed);
    }

    public void Unload()
    {
        _pendingUrl = null;
        _pendingLocalFile = null;
        _isMuted = true;
        CleanupTempLocalHtml();
        if (_wkWebView != IntPtr.Zero && OperatingSystem.IsMacOS())
        {
            try
            {
                EvalJs("document.querySelectorAll('video,audio').forEach(m=>{try{m.pause();m.muted=true;m.src='';}catch{}});");
                SendPtr(_wkWebView, sel_registerName("stopLoading"));
                var nsUrl = SendPtr(objc_getClass("NSURL"), sel_registerName("URLWithString:"), CreateNSString("about:blank"));
                if (nsUrl != IntPtr.Zero)
                {
                    var req = SendPtr(objc_getClass("NSURLRequest"), sel_registerName("requestWithURL:"), nsUrl);
                    if (req != IntPtr.Zero)
                        SendPtr(_wkWebView, sel_registerName("loadRequest:"), req);
                }
            }
            catch { }
        }
    }

    private void NavigateInternal(string rawUrl)
    {
        try
        {
            var url = rawUrl.Trim();
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                url = "https://" + url;

            if (Uri.TryCreate(url, UriKind.Absolute, out var parsed))
                url = parsed.AbsoluteUri;

            var nsUrl = SendPtr(objc_getClass("NSURL"), sel_registerName("URLWithString:"), CreateNSString(url));
            if (nsUrl == IntPtr.Zero) return;
            var req = SendPtr(objc_getClass("NSURLRequest"), sel_registerName("requestWithURL:"), nsUrl);
            if (req == IntPtr.Zero) return;
            SendPtr(_wkWebView, sel_registerName("loadRequest:"), req);
            ApplyAudioAndCrop();
        }
        catch { }
    }

    private void LoadLocalVideoInternal(string filePath, bool loop, double speed)
    {
        try
        {
            CleanupTempLocalHtml();
            var fileUri = new Uri(filePath).AbsoluteUri;
            var loopAttr = loop ? " loop" : "";
            var spdStr = Math.Clamp(speed > 0 ? speed : 1.0, 0.5, 2.0).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var html = $$"""
                <!DOCTYPE html><html><body style="margin:0;background:#000;overflow:hidden;display:flex;align-items:center;justify-content:center;width:100vw;height:100vh;">
                <video id="mv_local_vid" src="{{fileUri}}" autoplay{{loopAttr}} playsinline muted style="width:100%;height:100%;object-fit:contain;"></video>
                <script>const v=document.getElementById('mv_local_vid');if(v){v.addEventListener('loadedmetadata',()=>{v.playbackRate={{spdStr}};});}</script>
                </body></html>
                """;
            // Place temp HTML beside video (or temp dir) and scope allowingReadAccessToURL strictly to video's directory
            var videoDir = Path.GetDirectoryName(filePath);
            string htmlDir = (!string.IsNullOrWhiteSpace(videoDir) && Directory.Exists(videoDir)) ? videoDir : Path.GetTempPath();
            try
            {
                _tempLocalHtml = Path.Combine(htmlDir, $".mv_local_{Guid.NewGuid():N}.html");
                File.WriteAllText(_tempLocalHtml, html, System.Text.Encoding.UTF8);
            }
            catch
            {
                _tempLocalHtml = Path.Combine(Path.GetTempPath(), $"mv_local_{Guid.NewGuid():N}.html");
                File.WriteAllText(_tempLocalHtml, html, System.Text.Encoding.UTF8);
                htmlDir = "/";
            }

            var nsUrlCls = objc_getClass("NSURL");
            var htmlFileUrl = SendPtr(nsUrlCls, sel_registerName("fileURLWithPath:"), CreateNSString(_tempLocalHtml));
            var readAccessUrl = SendPtr(nsUrlCls, sel_registerName("fileURLWithPath:"), CreateNSString(htmlDir));
            SendPtr(_wkWebView, sel_registerName("loadFileURL:allowingReadAccessToURL:"), htmlFileUrl, readAccessUrl);
            ApplyAudioAndCrop();
        }
        catch { }
    }

    private void CleanupTempLocalHtml()
    {
        if (!string.IsNullOrWhiteSpace(_tempLocalHtml))
        {
            try { if (File.Exists(_tempLocalHtml)) File.Delete(_tempLocalHtml); } catch { }
            _tempLocalHtml = null;
        }
    }

    public void SyncPeriodicState()
    {
        if (_wkWebView != IntPtr.Zero && OperatingSystem.IsMacOS())
            ApplyAudioAndCrop();
    }

    public void GoBack()
    {
        if (_wkWebView != IntPtr.Zero && OperatingSystem.IsMacOS())
            try { SendPtr(_wkWebView, sel_registerName("goBack")); } catch { }
    }

    public void ReloadOrSyncLive()
    {
        if (_wkWebView == IntPtr.Zero || !OperatingSystem.IsMacOS()) return;
        EvalJs("(()=>{let live=false;document.querySelectorAll('video').forEach(v=>{if(v.readyState>=2)live=true;if(v.seekable&&v.seekable.length>0){const e=v.seekable.end(v.seekable.length-1);if(isFinite(e)&&e-v.currentTime>1.5){v.currentTime=Math.max(0,e-0.5);live=true;}}if(v.paused)v.play().catch(()=>{});});if(!live)location.reload();})();");
    }

    public void SetAudioAndCrop(bool unmuted, int gainPercent, bool cropEnabled, bool hoverLocked = false)
    {
        _isMuted = !unmuted;
        _gain = Math.Clamp(gainPercent, 0, 200);
        _cropEnabled = cropEnabled;
        _hoverLocked = hoverLocked;
        ApplyAudioAndCrop();
    }

    public void SetLocalPlayback(bool? paused = null, double? seekRatio = null, bool? loop = null, double? speed = null)
    {
        if (_wkWebView == IntPtr.Zero || !OperatingSystem.IsMacOS()) return;
        var cmds = new List<string>();
        if (paused.HasValue) cmds.Add(paused.Value ? "v.pause();" : "v.play().catch(()=>{});");
        if (seekRatio.HasValue) cmds.Add($"if(isFinite(v.duration))v.currentTime=v.duration*{seekRatio.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)};");
        if (loop.HasValue) cmds.Add($"v.loop={(loop.Value ? "true" : "false")};");
        if (speed.HasValue) cmds.Add($"v.playbackRate={speed.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)};");
        if (cmds.Count > 0)
            EvalJs($"(() => {{ const v = document.getElementById('mv_local_vid'); if (v) {{ {string.Join(" ", cmds)} }} }})();");
    }

    private void ApplyAudioAndCrop()
    {
        if (_wkWebView == IntPtr.Zero || !OperatingSystem.IsMacOS()) return;
        double gain = Math.Min(1.0, _gain / 100.0);
        string js = $$"""
            (() => {
              const muted = {{(_isMuted ? "true" : "false")}};
              const vol = {{gain.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
              const crop = {{(_cropEnabled ? "true" : "false")}};
              const hlock = {{(_hoverLocked ? "true" : "false")}};
              document.querySelectorAll('video, audio').forEach(m => { try { m.muted = muted; m.volume = vol; } catch {} });
              window.__mvHoverLocked = hlock;
              const hid = '__mv_mac_hlock__';
              const shid = '__mv_mac_hlock_shield__';
              let hst = document.getElementById(hid);
              let sh = document.getElementById(shid);
              if (hlock) {
                if (!hst) { hst = document.createElement('style'); hst.id = hid; (document.head || document.documentElement).appendChild(hst); }
                hst.textContent = 'body,body *{pointer-events:none!important;} #__mv_mac_hlock_shield__{position:fixed!important;inset:0!important;width:100vw!important;height:100vh!important;z-index:2147483647!important;background:transparent!important;pointer-events:all!important;cursor:default!important;}';
                if (!sh) { sh = document.createElement('div'); sh.id = shid; document.documentElement.appendChild(sh); }
              } else {
                if (hst) hst.remove();
                if (sh) sh.remove();
              }
              const sid = '__mv_mac_crop__';
              let st = document.getElementById(sid);
              if (crop) {
                if (!st) { st = document.createElement('style'); st.id = sid; (document.head || document.documentElement).appendChild(st); }
                st.textContent = 'html,body{overflow:hidden!important;background:#000!important;} video.__mv_c__{position:fixed!important;inset:0!important;width:100vw!important;height:100vh!important;object-fit:contain!important;z-index:2147483647!important;background:#000!important;}';
                let best = null, area = 0;
                document.querySelectorAll('video').forEach(v => { v.classList.remove('__mv_c__'); const r = v.getBoundingClientRect(); const a = (r.width||1)*(r.height||1); if (a > area) { area = a; best = v; } });
                if (best) best.classList.add('__mv_c__');
              } else if (st) { st.remove(); }
            })();
            """;
        EvalJs(js);
    }

    private void EvalJs(string js)
    {
        try
        {
            SendVoidPtrPtr(_wkWebView, sel_registerName("evaluateJavaScript:completionHandler:"), CreateNSString(js), IntPtr.Zero);
        }
        catch { }
    }
}
