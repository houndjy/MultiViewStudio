using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MultiViewStudio.Engines;
using MultiViewStudio.Models;

namespace MultiViewStudio.Controls;

public partial class MultiviewSlotControl : UserControl, IDisposable
{
    private static readonly string[] SupportedVideoExts = { ".mp4", ".mov", ".mkv", ".ts", ".m2ts", ".avi", ".webm", ".wmv", ".flv" };
    private static readonly double[] SpeedSteps = { 0.5, 1.0, 1.5, 2.0 };

    private SlotConfig _config = new();
    private AppSettings _settings = new();
    private MpvHostControl? _mpvHost;
    private OmtVideoEngine? _omtEngine;
    private NdiVideoEngine? _ndiEngine;
    private bool _webInitialized;
    private bool _isAudioActive;
    private bool _isMaximized;
    private bool _isHighMultiChannel;
    private bool _isSleeping;
    private bool _isDraggingSeek;
    private bool _suppressLocalCombo;
    private string? _lastLocalDropdownKey;
    private bool _isHeaderDragArmed;
    private Point _dragStartPoint;

    private double? _abLoopA;
    private double? _abLoopB;
    private double _lastLocalPos;
    private bool _eofHandled;

    private const int MaxReconnectAttempts = 10;

    private readonly DispatcherTimer _pollTimer;
    private long _lastFrameCount;
    private DateTime _lastFrameChangeUtc = DateTime.UtcNow;
    private DateTime _lastSourceLoadUtc = DateTime.MinValue;
    private DateTime _lastReconnectAttemptUtc = DateTime.MinValue;
    private int _reconnectAttempts;
    private bool _reconnectExhausted;
    private bool _wasConnected;
    private DateTime _disconnectStartUtc = DateTime.MinValue;
    private DateTime _disconnectStartLocal;
    private bool _disconnectLogged;
    private DateTime _silenceStartUtc = DateTime.MinValue;
    private DateTime _silenceStartLocal;
    private bool _silenceLogged;
    private DateTime _blackStartUtc = DateTime.MinValue;
    private DateTime _blackStartLocal;
    private bool _blackLogged;
    private DateTime _lastHwndBlackCheckUtc = DateTime.MinValue;
    private bool _lastHwndBlackResult;
    private long _webRxBytesWindow;
    private DateTime _lastWebRxSampleUtc = DateTime.UtcNow;
    private double _webCurrentMbps;
    private readonly Random _rng = new();
    private bool _disposed;

    public int SlotIndex { get; private set; }
    public SlotConfig Config => _config;
    public bool IsEditingName => NameBox.IsKeyboardFocusWithin || UrlBox.IsKeyboardFocusWithin;
    public bool IsSleeping => _isSleeping;
    public bool HasActiveNdi => !_isSleeping && _config.Kind == SourceKind.Ndi && _ndiEngine?.IsConnected == true;

    public event Action<int, bool>? AudioToggleRequested;
    public event Action<int>? SourceConfigRequested;
    public event Action<int>? MaximizeToggleRequested;
    public event Action<int, int>? SlotSwapRequested;
    public event Action<int, string>? NameChanged;
    public event Action<int, string>? UrlEdited;
    public event Action<int, string>? LocalFileDropped;
    public event Action<int, string, int>? WebShortcutReceived;
    public event Action<int>? SlotTargeted;
    public event Action? ConfigChanged;

    public MultiviewSlotControl()
    {
        InitializeComponent();
        MouseEnter += (_, _) => { if (!_settings.HoverLock) SlotTargeted?.Invoke(SlotIndex); };
        PreviewMouseDown += (_, _) => { if (!_settings.HoverLock) SlotTargeted?.Invoke(SlotIndex); };
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _pollTimer.Tick += PollTimer_Tick;
        _pollTimer.Start();
    }

    public void Bind(int slotIndex, SlotConfig config, AppSettings settings, bool isAudioActive, bool isMaximized, bool isHighMultiChannel = false)
    {
        CloseAllActiveEvents();
        _reconnectAttempts = 0;
        _reconnectExhausted = false;
        _wasConnected = false;
        _lastLocalDropdownKey = null;

        SlotIndex = slotIndex;
        _config = config;
        _settings = settings;
        _isAudioActive = isAudioActive;
        _isMaximized = isMaximized;
        _isHighMultiChannel = isHighMultiChannel;

        UpdateHeaderAndChrome();
        LoadActiveSource();
    }

    public void UpdateViewFlags(AppSettings settings, bool isAudioActive, bool isMaximized, bool isHighMultiChannel = false)
    {
        _settings = settings;
        _isAudioActive = isAudioActive;
        _isMaximized = isMaximized;
        _isHighMultiChannel = isHighMultiChannel;

        UpdateHeaderAndChrome();
        ApplyAudioState();
        if (_config.Kind == SourceKind.Web && _webInitialized)
            _ = WebView2SharedEnvironment.ApplyHoverLockAsync(WebPlayer, _settings.HoverLock);
        int maxFps = (_settings.LimitMultiViewFpsTo30 && _isHighMultiChannel && !_isMaximized) ? 30 : 0;
        if (_omtEngine != null) _omtEngine.MaxRenderFps = maxFps;
        if (_ndiEngine != null) _ndiEngine.MaxRenderFps = maxFps;
        _mpvHost?.ApplySettings(settings);
    }

    public void ReloadOmtOrNdiIfActive()
    {
        if (!_isSleeping && !string.IsNullOrWhiteSpace(_config.Url) && _config.Kind is SourceKind.Omt or SourceKind.Ndi)
            LoadActiveSource();
    }

    public void SetSleeping(bool sleep)
    {
        if (_config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url))
            return;
        if (_isSleeping == sleep) return;
        _isSleeping = sleep;
        UpdateHeaderAndChrome();
        LoadActiveSource();
    }

    public double GetCurrentNetworkMbps()
    {
        if (_isSleeping || _config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url))
            return 0;

        if (_config.Kind == SourceKind.Omt)
            return _omtEngine?.CurrentMbps ?? 0;

        if (_config.Kind is SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls)
            return _mpvHost?.CurrentNetworkMbps ?? 0;

        if (_config.Kind == SourceKind.Web && _webInitialized)
        {
            var now = DateTime.UtcNow;
            double sec = (now - _lastWebRxSampleUtc).TotalSeconds;
            if (sec >= 0.8)
            {
                long bytes = Interlocked.Exchange(ref _webRxBytesWindow, 0);
                _lastWebRxSampleUtc = now;
                _webCurrentMbps = (bytes * 8.0) / (sec * 1_000_000.0);
            }
            return _webCurrentMbps;
        }
        return 0;
    }

    public double GetLocalDiskReadMbps() =>
        !_isSleeping && _config.Kind == SourceKind.Local ? (_mpvHost?.CurrentLocalReadMbps ?? 0) : 0;

    private void UpdateHeaderAndChrome()
    {
        SlotNumBtn.Content = (SlotIndex + 1).ToString();
        if (!NameBox.IsKeyboardFocusWithin)
            NameBox.Text = _config.Name;

        if (!UrlBox.IsKeyboardFocusWithin)
            UrlBox.Text = string.IsNullOrWhiteSpace(_config.Url) ? "(소스 미지정)" : Services.SecretProtector.SanitizeUrlForLogs(_config.Url);
        UrlBox.ToolTip = string.IsNullOrWhiteSpace(_config.Url) ? "클릭하여 주소 입력" : Services.SecretProtector.SanitizeUrlForLogs(_config.Url);

        PlatformText.Text = _config.PlatformLabel;
        try
        {
            PlatformBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_config.GetBadgeHex()));
        }
        catch { }

        HeaderBar.Visibility = _settings.CleanView ? Visibility.Collapsed : Visibility.Visible;
        CleanLabelText.Visibility = _settings.CleanView ? Visibility.Visible : Visibility.Collapsed;
        CleanLabelText.Text = $"[{SlotIndex + 1}] {_config.Name}";

        StatsStrip.Visibility = _settings.ShowStatsOverlay ? Visibility.Visible : Visibility.Collapsed;
        VuMeterPanel.Visibility = _settings.ShowVuMeters ? Visibility.Visible : Visibility.Collapsed;
        VuColumn.Width = _settings.ShowVuMeters ? new GridLength(12) : new GridLength(0);

        BackBtn.Visibility = _config.Kind == SourceKind.Web ? Visibility.Visible : Visibility.Collapsed;
        CropBtn.Visibility = _config.Kind == SourceKind.Web ? Visibility.Visible : Visibility.Collapsed;
        CropBtn.Style = (Style)FindResource(_config.WebCropEnabled ? "MvAccentButtonStyle" : "MvButtonStyle");

        SleepBtn.Content = _isSleeping ? "▶" : "⏸";
        SleepBtn.Style = (Style)FindResource(_isSleeping ? "MvAccentButtonStyle" : "MvButtonStyle");

        MaxBtn.Content = _isMaximized ? "↙" : "⛶";
        LocalControlBar.Visibility = _config.Kind == SourceKind.Local ? Visibility.Visible : Visibility.Collapsed;

        // Audio active visual highlight
        if (_isAudioActive)
        {
            OuterBorder.BorderBrush = (Brush)FindResource("AudioActiveBrush");
            SlotNumBtn.Background = (Brush)FindResource("AudioActiveBrush");
            SlotNumBtn.Foreground = Brushes.White;
            AudioBtn.Content = $"🔊 {_config.VolumeGain}%";
        }
        else
        {
            OuterBorder.BorderBrush = (Brush)FindResource("BorderBrushTheme");
            SlotNumBtn.SetResourceReference(BackgroundProperty, "ButtonBgBrush");
            SlotNumBtn.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            AudioBtn.Content = "🔇";
        }

        if (_config.Kind == SourceKind.Local)
        {
            LocalLoopBtn.Style = (Style)FindResource(_config.LocalLoop ? "MvAccentButtonStyle" : "MvButtonStyle");
            LocalAutoNextBtn.Style = (Style)FindResource(_config.LocalAutoNext ? "MvAccentButtonStyle" : "MvButtonStyle");
            LocalAbBtn.Style = (Style)FindResource((_abLoopA.HasValue || _abLoopB.HasValue) ? "MvAccentButtonStyle" : "MvButtonStyle");
            LocalAbBtn.Content = _abLoopA.HasValue && _abLoopB.HasValue ? "A-B*" : (_abLoopA.HasValue ? "A-?" : "A-B");
            LocalSpeedBtn.Content = $"{(_config.LocalSpeed > 0 ? _config.LocalSpeed : 1.0):0.0}x";
            PopulateLocalDropdown();
        }
    }

    private void PopulateLocalDropdown()
    {
        string folder = _config.LocalWatchFolder;
        if (string.IsNullOrWhiteSpace(folder) && !string.IsNullOrWhiteSpace(_config.Url))
            folder = Path.GetDirectoryName(_config.Url) ?? "";
        string cacheKey = $"{folder}|{_config.Url}";
        if (string.Equals(_lastLocalDropdownKey, cacheKey, StringComparison.OrdinalIgnoreCase) && LocalFileCombo.Items.Count > 0)
            return;
        _lastLocalDropdownKey = cacheKey;

        _suppressLocalCombo = true;
        try
        {
            LocalFileCombo.Items.Clear();

            var files = new List<string>();
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                files.AddRange(Directory.EnumerateFiles(folder)
                    .Where(f => SupportedVideoExts.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .OrderBy(Path.GetFileName));
            }
            if (!string.IsNullOrWhiteSpace(_config.Url) && File.Exists(_config.Url) && !files.Contains(_config.Url, StringComparer.OrdinalIgnoreCase))
            {
                files.Insert(0, _config.Url);
            }

            foreach (var f in files)
            {
                LocalFileCombo.Items.Add(new ComboBoxItem
                {
                    Content = Path.GetFileName(f),
                    Tag = f,
                    ToolTip = f
                });
            }

            var selected = LocalFileCombo.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag as string, _config.Url, StringComparison.OrdinalIgnoreCase));
            if (selected != null) LocalFileCombo.SelectedItem = selected;
            else if (LocalFileCombo.Items.Count == 0)
            {
                LocalFileCombo.Items.Add(new ComboBoxItem { Content = "(폴더에 영상 없음 — 📁 클릭 또는 파일 드롭)", Tag = "" });
                LocalFileCombo.SelectedIndex = 0;
            }
        }
        finally
        {
            _suppressLocalCombo = false;
        }
    }

    private async void LoadActiveSource()
    {
        // Stop inactive engines first
        if (_config.Kind != SourceKind.Omt)
        {
            _omtEngine?.Stop();
        }
        if (_config.Kind != SourceKind.Ndi)
        {
            _ndiEngine?.Stop();
        }
        if (_config.Kind is not (SourceKind.Omt or SourceKind.Ndi))
        {
            OmtImage.Visibility = Visibility.Collapsed;
        }
        if (_config.Kind is not (SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls or SourceKind.Local))
        {
            _mpvHost?.Stop();
            MpvContainer.Visibility = Visibility.Collapsed;
        }
        if (_config.Kind != SourceKind.Web)
        {
            if (_webInitialized && WebPlayer.CoreWebView2 != null)
            {
                WebPlayer.CoreWebView2.IsMuted = true;
                try { WebPlayer.CoreWebView2.Navigate("about:blank"); } catch { }
            }
            WebPlayer.Visibility = Visibility.Collapsed;
        }

        if (_isSleeping)
        {
            CloseAllActiveEvents();
            _reconnectAttempts = 0;
            _reconnectExhausted = false;
            _wasConnected = false;
            _omtEngine?.Stop();
            _ndiEngine?.Stop();
            OmtImage.Visibility = Visibility.Collapsed;
            _mpvHost?.Stop();
            MpvContainer.Visibility = Visibility.Collapsed;
            if (_webInitialized && WebPlayer.CoreWebView2 != null)
            {
                WebPlayer.CoreWebView2.IsMuted = true;
                try { WebPlayer.CoreWebView2.Navigate("about:blank"); } catch { }
            }
            WebPlayer.Visibility = Visibility.Collapsed;
            PlaceholderPanel.Visibility = Visibility.Visible;
            PlaceholderTitle.Text = Services.L10n.T("슬롯 일시중지 (절전 모드)", "Slot Paused (Sleep Mode)");
            PlaceholderSub.Text = Services.L10n.T("CPU/GPU 리소스를 절약 중입니다. 헤더의 ▶ 버튼을 눌러 다시 재생하세요.", "Saving CPU/GPU resources. Click ▶ in the header to resume.");
            SetStatusPill("SLEEP", "#64748B", Services.L10n.T("절전 중", "Sleeping"));
            return;
        }

        if (_config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url))
        {
            CloseAllActiveEvents();
            _reconnectAttempts = 0;
            _reconnectExhausted = false;
            _wasConnected = false;
            _omtEngine?.Stop();
            _ndiEngine?.Stop();
            _mpvHost?.Stop();
            PlaceholderPanel.Visibility = Visibility.Visible;
            PlaceholderTitle.Text = _config.Kind == SourceKind.Empty
                ? Services.L10n.T("소스를 설정하세요", "Configure Source")
                : $"{_config.PlatformLabel} " + Services.L10n.T("주소가 비어 있습니다", "URL is empty");
            PlaceholderSub.Text = _config.Kind == SourceKind.Local
                ? Services.L10n.T("하단 📁 버튼을 누르거나 탐색기에서 영상 파일을 이 슬롯으로 드래그 앤 드롭하세요", "Click 📁 below or drag & drop a video file onto this slot")
                : Services.L10n.T("클릭하거나 ⚙ 버튼으로 웹 · NDI · OMT · SRT · RTMP · 로컬 영상을 연결하세요", "Click or use ⚙ to connect Web, NDI, OMT, SRT, RTMP, or Local Video");
            SetStatusPill("IDLE", "#475569", Services.L10n.T("대기 중", "Idle"));
            return;
        }

        PlaceholderPanel.Visibility = Visibility.Collapsed;
        _lastFrameCount = 0;
        _lastFrameChangeUtc = DateTime.UtcNow;
        _lastSourceLoadUtc = DateTime.UtcNow;
        CloseActiveBlackEvent();
        CloseActiveSilenceEvent();
        _eofHandled = false;
        _abLoopA = null;
        _abLoopB = null;

        bool blackEnabled = IsBlackDetectionActiveForSlot();

        switch (_config.Kind)
        {
            case SourceKind.Web:
                WebPlayer.Visibility = Visibility.Visible;
                SetStatusPill("LIVE", "#DC2626", "WebView2 loading...");
                await LoadWebAsync(_config.Url);
                break;

            case SourceKind.Omt:
                OmtImage.Visibility = Visibility.Visible;
                _omtEngine ??= new OmtVideoEngine(OmtImage);
                _omtEngine.BlackDetectionEnabled = blackEnabled;
                _omtEngine.MaxRenderFps = (_settings.LimitMultiViewFpsTo30 && _isHighMultiChannel && !_isMaximized) ? 30 : 0;
                _omtEngine.SetAudioState(_isAudioActive, _config.VolumeGain, _settings.AudioOutputDeviceId);
                _omtEngine.Start(_config.Url, _config.OmtPreviewQuality, _settings.AudioOutputDeviceId);
                SetStatusPill("OMT", "#0891B2", _config.OmtPreviewQuality ? "OMT Preview connecting..." : "OMT HQ connecting...");
                break;

            case SourceKind.Ndi:
                OmtImage.Visibility = Visibility.Visible;
                _ndiEngine ??= new NdiVideoEngine(OmtImage);
                _ndiEngine.BlackDetectionEnabled = blackEnabled;
                _ndiEngine.MaxRenderFps = (_settings.LimitMultiViewFpsTo30 && _isHighMultiChannel && !_isMaximized) ? 30 : 0;
                _ndiEngine.SetAudioState(_isAudioActive, _config.VolumeGain, _settings.AudioOutputDeviceId);
                _ndiEngine.Start(_config.Url, _config.NdiLowBandwidth, _settings.AudioOutputDeviceId);
                SetStatusPill("NDI", "#0EA5E9", _config.NdiLowBandwidth ? "NDI Preview connecting..." : "NDI HQ connecting...");
                break;

            case SourceKind.Srt:
            case SourceKind.Rtmp:
            case SourceKind.Hls:
            case SourceKind.Local:
                MpvContainer.Visibility = Visibility.Visible;
                if (_mpvHost == null)
                {
                    _mpvHost = new MpvHostControl();
                    _mpvHost.VideoDoubleClicked += () => Dispatcher.Invoke(() => { if (!_settings.HoverLock) MaximizeToggleRequested?.Invoke(SlotIndex); });
                    _mpvHost.VideoInteracted += () => Dispatcher.Invoke(() => { if (!_settings.HoverLock) SlotTargeted?.Invoke(SlotIndex); });
                    MpvContainer.Content = _mpvHost;
                }
                _mpvHost.SetAudioState(_isAudioActive, _config.VolumeGain);
                _mpvHost.Load(_config, _settings);
                SetStatusPill(_config.Kind == SourceKind.Local ? "LOCAL" : _config.PlatformLabel,
                    _config.Kind == SourceKind.Local ? "#DB2777" : "#10B981",
                    "Connecting decoder...");
                break;
        }
    }

    private async Task LoadWebAsync(string rawUrl)
    {
        try
        {
            if (!_webInitialized)
            {
                await WebView2SharedEnvironment.EnsureInitializedAsync(WebPlayer, _settings.PreferEmbeddedWebView2, _settings.UseInPrivateWebMode);
                WebPlayer.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                WebView2SharedEnvironment.ApplySecuritySettings(WebPlayer.CoreWebView2);

                // Block web player shortcuts (e.g., YouTube 1~9 jump) and forward to MultiView Studio
                await WebView2SharedEnvironment.InstallShortcutInterceptorAsync(WebPlayer.CoreWebView2);
                WebPlayer.CoreWebView2.WebMessageReceived += (_, args) =>
                {
                    try
                    {
                        var raw = args.TryGetWebMessageAsString();
                        if (string.IsNullOrWhiteSpace(raw)) return;
                        using var doc = System.Text.Json.JsonDocument.Parse(raw);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("type", out var t))
                        {
                            var msgType = t.GetString();
                            if (msgType == "mv_slot_focus")
                            {
                                Dispatcher.Invoke(() => { if (!_settings.HoverLock) SlotTargeted?.Invoke(SlotIndex); });
                            }
                            else if (msgType == "mv_shortcut")
                            {
                                var action = root.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";
                                int index = root.TryGetProperty("index", out var idxEl) ? idxEl.GetInt32() : -1;
                                Dispatcher.Invoke(() => WebShortcutReceived?.Invoke(SlotIndex, action, index));
                            }
                        }
                    }
                    catch { }
                };

                // Prevent separate popup windows (e.g., SOOP stream links) and open inside this slot instead
                WebPlayer.CoreWebView2.NewWindowRequested += (_, args) =>
                {
                    args.Handled = true;
                    if (!string.IsNullOrWhiteSpace(args.Uri))
                    {
                        WebPlayer.CoreWebView2.Navigate(args.Uri);
                    }
                };

                // Keep slot URL display and config synced when navigating inside the slot (mask sensitive query tokens)
                WebPlayer.CoreWebView2.SourceChanged += (_, _) =>
                {
                    var currentUri = WebPlayer.Source?.ToString();
                    if (!string.IsNullOrWhiteSpace(currentUri) &&
                        !currentUri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                    {
                        var safeUri = Services.SecretProtector.SanitizeUrlForLogs(currentUri);
                        Dispatcher.Invoke(() =>
                        {
                            _config.Url = currentUri;
                            if (!UrlBox.IsKeyboardFocusWithin)
                                UrlBox.Text = safeUri;
                            UrlBox.ToolTip = safeUri;
                        });
                    }
                };

                // Lightweight WebView2 network RX byte counter for accurate APP Mbps monitoring
                WebPlayer.CoreWebView2.WebResourceResponseReceived += (_, args) =>
                {
                    try
                    {
                        if (args.Response?.Headers != null &&
                            args.Response.Headers.Contains("Content-Length") &&
                            long.TryParse(args.Response.Headers.GetHeader("Content-Length"), out long cl) && cl > 0)
                        {
                            Interlocked.Add(ref _webRxBytesWindow, cl);
                        }
                    }
                    catch { }
                };

                WebPlayer.CoreWebView2.NavigationCompleted += async (_, _) =>
                {
                    await WebView2SharedEnvironment.ApplyCropAndGainAsync(WebPlayer, _config.WebCropEnabled, _config.VolumeGain);
                    await WebView2SharedEnvironment.ApplyHoverLockAsync(WebPlayer, _settings.HoverLock);
                    if (_config.WebCropEnabled)
                    {
                        await Task.Delay(1500);
                        await WebView2SharedEnvironment.ApplyCropAndGainAsync(WebPlayer, _config.WebCropEnabled, _config.VolumeGain);
                        await WebView2SharedEnvironment.ApplyHoverLockAsync(WebPlayer, _settings.HoverLock);
                    }
                };
                _webInitialized = true;
            }

            if (WebPlayer.CoreWebView2 == null) return;
            WebPlayer.CoreWebView2.IsMuted = !_isAudioActive;

            string url = rawUrl.Trim();
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                url = "https://" + url;

            WebPlayer.CoreWebView2.Navigate(url);
            StatsText.Text = $"{_config.PlatformLabel} · WebView2" + (_config.WebCropEnabled ? " · Crop ON" : "");
        }
        catch (Exception ex)
        {
            SetStatusPill("ERR", "#DC2626", $"WebView2 오류: {ex.Message}");
        }
    }

    private void ApplyAudioState()
    {
        if (_config.Kind == SourceKind.Web && _webInitialized && WebPlayer.CoreWebView2 != null)
        {
            WebPlayer.CoreWebView2.IsMuted = !_isAudioActive;
            _ = WebView2SharedEnvironment.ApplyCropAndGainAsync(WebPlayer, _config.WebCropEnabled, _config.VolumeGain);
        }
        else if (_config.Kind == SourceKind.Omt && _omtEngine != null)
        {
            _omtEngine.SetAudioState(_isAudioActive, _config.VolumeGain, _settings.AudioOutputDeviceId);
        }
        else if (_config.Kind == SourceKind.Ndi && _ndiEngine != null)
        {
            _ndiEngine.SetAudioState(_isAudioActive, _config.VolumeGain, _settings.AudioOutputDeviceId);
        }
        else if (_mpvHost != null)
        {
            _mpvHost.SetAudioState(_isAudioActive, _config.VolumeGain);
        }
    }

    public async void SyncToLiveOrReload()
    {
        _reconnectAttempts = 0;
        _reconnectExhausted = false;
        _lastReconnectAttemptUtc = DateTime.MinValue;
        if (_config.Kind == SourceKind.Web && _webInitialized)
        {
            await WebView2SharedEnvironment.SyncLiveAsync(WebPlayer);
        }
        else if (_config.Kind is SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls or SourceKind.Omt or SourceKind.Ndi)
        {
            LoadActiveSource();
        }
    }

    private void SetStatusPill(string label, string hex, string stats)
    {
        StatusPillText.Text = label;
        try { StatusPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); } catch { }
        StatsText.Text = stats;
    }

    private bool IsBlackDetectionActiveForSlot() =>
        _settings.EnableBlackAlert &&
        _config.EnableBlackAlert &&
        !_isSleeping &&
        _config.Kind is not (SourceKind.Empty or SourceKind.Web) &&
        !string.IsNullOrWhiteSpace(_config.Url);

    private void PollTimer_Tick(object? sender, EventArgs e)
    {
        if (_disposed || _isSleeping || _config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url))
        {
            SetVuBars(0, 0);
            CloseAllActiveEvents();
            return;
        }

        bool blackEnabled = IsBlackDetectionActiveForSlot();
        if (_omtEngine != null) _omtEngine.BlackDetectionEnabled = blackEnabled;
        if (_ndiEngine != null) _ndiEngine.BlackDetectionEnabled = blackEnabled;

        double vuHeight = Math.Max(20, VuMeterPanel.ActualHeight - 10);
        bool alertTriggered = false;
        bool isSilentNow = false;
        bool isBlackNow = false;
        bool isStreamDisconnected = false;

        if (_config.Kind == SourceKind.Omt && _omtEngine != null)
        {
            double lNorm = Math.Clamp((_omtEngine.PeakLeftDb + 60.0) / 60.0, 0, 1);
            double rNorm = Math.Clamp((_omtEngine.PeakRightDb + 60.0) / 60.0, 0, 1);
            SetVuBars(lNorm * vuHeight, rNorm * vuHeight);

            if (_omtEngine.IsConnected)
            {
                HandleStreamReconnected();
                SetStatusPill("⚡ OMT", "#0891B2", _omtEngine.StatsText);
                if (_omtEngine.ReceivedVideoFrames != _lastFrameCount)
                {
                    _lastFrameCount = _omtEngine.ReceivedVideoFrames;
                    _lastFrameChangeUtc = DateTime.UtcNow;
                }
                else if (_settings.EnableFreezeAlert && (DateTime.UtcNow - _lastFrameChangeUtc).TotalSeconds > 5)
                {
                    alertTriggered = true;
                    SetStatusPill("⚠ FREEZE", "#DC2626", Services.L10n.T("OMT 프레임 정지 감지", "OMT Freeze Detected"));
                }

                isBlackNow = blackEnabled && _omtEngine.IsCurrentFrameBlack;
                // Silence alert only when slot is unmuted (active audio)
                if (_isAudioActive)
                {
                    double peakDb = Math.Max(_omtEngine.PeakLeftDb, _omtEngine.PeakRightDb);
                    isSilentNow = _settings.SilenceAlertThresholdDb < 0 && peakDb <= _settings.SilenceAlertThresholdDb;
                }
            }
            else if ((DateTime.UtcNow - _lastSourceLoadUtc).TotalSeconds < 6.0)
            {
                SetStatusPill("OMT", "#0891B2", Services.L10n.T("OMT 연결 중...", "Connecting OMT..."));
            }
            else
            {
                alertTriggered = true;
                isStreamDisconnected = true;
                SetStatusPill(FormatReconnectPill(), "#DC2626", _omtEngine.StatsText);
                TryAutoReconnect();
            }
        }
        else if (_config.Kind == SourceKind.Ndi && _ndiEngine != null)
        {
            double lNorm = Math.Clamp((_ndiEngine.PeakLeftDb + 60.0) / 60.0, 0, 1);
            double rNorm = Math.Clamp((_ndiEngine.PeakRightDb + 60.0) / 60.0, 0, 1);
            SetVuBars(lNorm * vuHeight, rNorm * vuHeight);

            if (_ndiEngine.IsConnected)
            {
                HandleStreamReconnected();
                SetStatusPill("⚡ NDI", "#0EA5E9", _ndiEngine.StatsText);
                if (_ndiEngine.ReceivedVideoFrames != _lastFrameCount)
                {
                    _lastFrameCount = _ndiEngine.ReceivedVideoFrames;
                    _lastFrameChangeUtc = DateTime.UtcNow;
                }
                else if (_settings.EnableFreezeAlert && (DateTime.UtcNow - _lastFrameChangeUtc).TotalSeconds > 5)
                {
                    alertTriggered = true;
                    SetStatusPill("⚠ FREEZE", "#DC2626", Services.L10n.T("NDI 프레임 정지 감지", "NDI Freeze Detected"));
                }

                isBlackNow = blackEnabled && _ndiEngine.IsCurrentFrameBlack;
                if (_isAudioActive)
                {
                    double peakDb = Math.Max(_ndiEngine.PeakLeftDb, _ndiEngine.PeakRightDb);
                    isSilentNow = _settings.SilenceAlertThresholdDb < 0 && peakDb <= _settings.SilenceAlertThresholdDb;
                }
            }
            else if ((DateTime.UtcNow - _lastSourceLoadUtc).TotalSeconds < 6.0)
            {
                SetStatusPill("NDI", "#0EA5E9", Services.L10n.T("NDI 연결 중...", "Connecting NDI..."));
            }
            else
            {
                alertTriggered = true;
                isStreamDisconnected = true;
                SetStatusPill(FormatReconnectPill(), "#DC2626", _ndiEngine.StatsText);
                TryAutoReconnect();
            }
        }
        else if (_config.Kind is SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls or SourceKind.Local && _mpvHost != null)
        {
            var (pos, dur, idle, paused, eof, stats, frames) = _mpvHost.PollStats();
            if (_config.Kind == SourceKind.Local)
            {
                _lastLocalPos = pos;
                LocalPlayBtn.Content = paused ? "▶" : "⏸";
                if (!_isDraggingSeek && dur > 0)
                {
                    LocalSeekSlider.Maximum = dur;
                    LocalSeekSlider.Value = Math.Clamp(pos, 0, dur);
                }
                LocalTimeText.Text = $"{FormatSeconds(pos)} / {FormatSeconds(dur)}";
                SetStatusPill(paused ? "⏸ PAUSE" : "▶ PLAY", "#DB2777", stats);

                if (eof && _config.LocalAutoNext && !_config.LocalLoop && !_eofHandled)
                {
                    _eofHandled = true;
                    AdvanceLocalPlaylist();
                }

                if (!idle && !paused)
                {
                    var (al, ar) = Services.ProcessAudioMeterService.GetAppPeak(_settings.AudioOutputDeviceId);
                    if (_isAudioActive)
                    {
                        float peak = Math.Max(al, ar);
                        double db = peak > 0.00001f ? Math.Max(-60, 20 * Math.Log10(peak)) : -60;
                        isSilentNow = _settings.SilenceAlertThresholdDb < 0 && db <= _settings.SilenceAlertThresholdDb;
                        SetVuBars(Math.Clamp(al * 1.4, 0.02, 1.0) * vuHeight, Math.Clamp(ar * 1.4, 0.02, 1.0) * vuHeight);
                    }
                    else
                    {
                        double simLvl = 0.28 + _rng.NextDouble() * 0.38;
                        SetVuBars(simLvl * vuHeight, Math.Clamp(simLvl + (_rng.NextDouble() * 0.1 - 0.05), 0, 1) * vuHeight);
                    }
                    isBlackNow = blackEnabled && SampleHwndBlackThrottled(_mpvHost.VideoHwnd);
                }
                else SetVuBars(0, 0);
            }
            else
            {
                bool srtErr = _config.Kind == SourceKind.Srt && !string.IsNullOrWhiteSpace(_mpvHost.SrtLastError) && !_mpvHost.IsSrtBridgeConnected;
                double sinceLoadSec = (DateTime.UtcNow - _lastSourceLoadUtc).TotalSeconds;
                bool inStartupGrace = idle && !srtErr && sinceLoadSec < 6.0;
                if (inStartupGrace)
                {
                    string waitLabel = _config.Kind == SourceKind.Srt && _mpvHost.IsSrtBridgeConnected
                        ? Services.L10n.T("SRT 수신 중 — 첫 키프레임 대기...", "SRT connected — waiting for keyframe...")
                        : Services.L10n.T("스트림 연결 중...", "Connecting stream...");
                    SetStatusPill(_config.PlatformLabel, "#0EA5E9", waitLabel);
                    SetVuBars(0, 0);
                }
                else if (idle || srtErr)
                {
                    alertTriggered = true;
                    isStreamDisconnected = true;
                    string errStats = srtErr ? _mpvHost.SrtLastError : stats;
                    SetStatusPill(FormatReconnectPill(), "#DC2626", errStats);
                    SetVuBars(0, 0);
                    TryAutoReconnect();
                }
                else
                {
                    HandleStreamReconnected();
                    SetStatusPill("● LIVE", "#10B981", stats);
                    var (al, ar) = Services.ProcessAudioMeterService.GetAppPeak(_settings.AudioOutputDeviceId);
                    if (_isAudioActive)
                    {
                        float peak = Math.Max(al, ar);
                        double db = peak > 0.00001f ? Math.Max(-60, 20 * Math.Log10(peak)) : -60;
                        isSilentNow = _settings.SilenceAlertThresholdDb < 0 && db <= _settings.SilenceAlertThresholdDb;
                        SetVuBars(Math.Clamp(al * 1.4, 0.02, 1.0) * vuHeight, Math.Clamp(ar * 1.4, 0.02, 1.0) * vuHeight);
                    }
                    else
                    {
                        double simLvl = 0.25 + _rng.NextDouble() * 0.42;
                        SetVuBars(simLvl * vuHeight, Math.Clamp(simLvl + (_rng.NextDouble() * 0.1 - 0.05), 0, 1) * vuHeight);
                    }
                    isBlackNow = blackEnabled && SampleHwndBlackThrottled(_mpvHost.VideoHwnd);
                    if (frames != _lastFrameCount)
                    {
                        _lastFrameCount = frames;
                        _lastFrameChangeUtc = DateTime.UtcNow;
                    }
                    else if (_settings.EnableFreezeAlert && (DateTime.UtcNow - _lastFrameChangeUtc).TotalSeconds > 6)
                    {
                        alertTriggered = true;
                        SetStatusPill("⚠ FREEZE", "#DC2626", Services.L10n.T("영상 멈춤 감지", "Video Freeze Detected"));
                    }
                }
            }
        }
        else if (_config.Kind == SourceKind.Web && _webInitialized && WebPlayer.CoreWebView2 != null)
        {
            bool playingAudio = WebPlayer.CoreWebView2.IsDocumentPlayingAudio;
            if (playingAudio)
            {
                int bpid = (int)WebPlayer.CoreWebView2.BrowserProcessId;
                var (wl, wr) = Services.ProcessAudioMeterService.GetWebPeak(_settings.AudioOutputDeviceId, bpid);
                if (_isAudioActive)
                {
                    float peak = Math.Max(wl, wr);
                    double db = peak > 0.00001f ? Math.Max(-60, 20 * Math.Log10(peak)) : -60;
                    isSilentNow = _settings.SilenceAlertThresholdDb < 0 && db <= _settings.SilenceAlertThresholdDb;
                    SetVuBars(Math.Clamp(wl * 1.4, 0.02, 1.0) * vuHeight, Math.Clamp(wr * 1.4, 0.02, 1.0) * vuHeight);
                }
                else
                {
                    double lvl = 0.30 + _rng.NextDouble() * 0.45;
                    SetVuBars(lvl * vuHeight, Math.Clamp(lvl + (_rng.NextDouble() * 0.1 - 0.05), 0, 1) * vuHeight);
                }
            }
            else
            {
                // Muted web slots must NOT trigger false silence alerts
                isSilentNow = _isAudioActive && _settings.SilenceAlertThresholdDb < 0;
                SetVuBars(2, 2);
            }
            SetStatusPill("● LIVE", "#DC2626", $"{_config.PlatformLabel} | WebView2" + (_config.WebCropEnabled ? " | Crop ON" : ""));
        }

        // Disconnect event logging (only after stream had connected at least once)
        if (isStreamDisconnected)
        {
            if (_wasConnected && !_disconnectLogged)
            {
                _disconnectLogged = true;
                _disconnectStartUtc = DateTime.UtcNow;
                _disconnectStartLocal = DateTime.Now;
                Services.BlackEventLogger.LogEventStart("DISCONNECT", SlotIndex + 1, _config.Name, _config.Url);
            }
        }

        // Full-black detection (configurable 1..30s threshold, default 3s; skipped for Web/Sleep/Empty/Disabled slots)
        double blackThresholdSec = Math.Clamp(_settings.BlackAlertDurationSec, 1.0, 30.0);
        if (blackEnabled && isBlackNow)
        {
            if (_blackStartUtc == DateTime.MinValue)
            {
                _blackStartUtc = DateTime.UtcNow;
                _blackStartLocal = DateTime.Now;
            }
            if ((DateTime.UtcNow - _blackStartUtc).TotalSeconds >= blackThresholdSec)
            {
                alertTriggered = true;
                SetStatusPill("⚠ BLACK", "#DC2626", Services.L10n.T("블랙 화면 감지 (로그 기록됨)", "Black Screen Detected (Logged)"));
                if (!_blackLogged)
                {
                    _blackLogged = true;
                    Services.BlackEventLogger.LogBlackStart(SlotIndex + 1, _config.Name, _config.Url);
                }
            }
        }
        else
        {
            CloseActiveBlackEvent();
        }

        // Silence detection: border-only red highlight when <= threshold persists (never on muted/sleeping slots)
        bool silenceBorderAlert = false;
        if (_isAudioActive && !_isSleeping && isSilentNow)
        {
            if (_silenceStartUtc == DateTime.MinValue)
            {
                _silenceStartUtc = DateTime.UtcNow;
                _silenceStartLocal = DateTime.Now;
            }
            if ((DateTime.UtcNow - _silenceStartUtc).TotalSeconds >= Math.Max(0.5, _settings.SilenceAlertDurationSec))
            {
                silenceBorderAlert = true;
                if (!_silenceLogged)
                {
                    _silenceLogged = true;
                    Services.BlackEventLogger.LogEventStart("SILENCE", SlotIndex + 1, _config.Name, _config.Url, $"{_settings.SilenceAlertThresholdDb}dB");
                }
            }
        }
        else
        {
            CloseActiveSilenceEvent();
        }

        if (alertTriggered || silenceBorderAlert)
        {
            OuterBorder.BorderBrush = (Brush)FindResource("DangerBrush");
        }
        else if (_isAudioActive)
        {
            OuterBorder.BorderBrush = (Brush)FindResource("AudioActiveBrush");
        }
        else
        {
            OuterBorder.BorderBrush = (Brush)FindResource("BorderBrushTheme");
        }
    }

    private bool SampleHwndBlackThrottled(IntPtr hwnd)
    {
        if (!IsBlackDetectionActiveForSlot() || hwnd == IntPtr.Zero) return false;
        // Stagger per slot (SlotIndex * 110ms) so 9 slots never invoke PrintWindow on the same UI tick
        var now = DateTime.UtcNow;
        if (_lastHwndBlackCheckUtc == DateTime.MinValue)
        {
            _lastHwndBlackCheckUtc = now.AddMilliseconds(-(950 - SlotIndex * 110));
            return false;
        }
        if ((now - _lastHwndBlackCheckUtc).TotalMilliseconds < 950)
            return _lastHwndBlackResult;
        _lastHwndBlackCheckUtc = now;
        _lastHwndBlackResult = Services.BlackEventLogger.IsHwndAllBlack(hwnd);
        return _lastHwndBlackResult;
    }

    private void HandleStreamReconnected()
    {
        if (_disconnectLogged && _disconnectStartUtc != DateTime.MinValue)
        {
            double outageSec = (DateTime.UtcNow - _disconnectStartUtc).TotalSeconds;
            Services.BlackEventLogger.LogReconnect(SlotIndex + 1, _config.Name, outageSec, _reconnectAttempts, _config.Url);
        }
        _disconnectLogged = false;
        _disconnectStartUtc = DateTime.MinValue;
        _wasConnected = true;
        _reconnectAttempts = 0;
        _reconnectExhausted = false;
    }

    private void CloseActiveBlackEvent()
    {
        if (_blackLogged && _blackStartUtc != DateTime.MinValue)
        {
            double dur = (DateTime.UtcNow - _blackStartUtc).TotalSeconds;
            Services.BlackEventLogger.LogBlackEnd(SlotIndex + 1, _config.Name, dur, _config.Url, _blackStartLocal);
        }
        _blackLogged = false;
        _blackStartUtc = DateTime.MinValue;
    }

    private void CloseActiveSilenceEvent()
    {
        if (_silenceLogged && _silenceStartUtc != DateTime.MinValue)
        {
            double dur = (DateTime.UtcNow - _silenceStartUtc).TotalSeconds;
            Services.BlackEventLogger.LogEventEnd("SILENCE", SlotIndex + 1, _config.Name, dur, _config.Url, _silenceStartLocal);
        }
        _silenceLogged = false;
        _silenceStartUtc = DateTime.MinValue;
    }

    private void CloseAllActiveEvents()
    {
        CloseActiveBlackEvent();
        CloseActiveSilenceEvent();
        if (_disconnectLogged && _disconnectStartUtc != DateTime.MinValue)
        {
            double dur = (DateTime.UtcNow - _disconnectStartUtc).TotalSeconds;
            Services.BlackEventLogger.LogEventEnd("DISCONNECT", SlotIndex + 1, _config.Name, dur, _config.Url, _disconnectStartLocal);
        }
        _disconnectLogged = false;
        _disconnectStartUtc = DateTime.MinValue;
    }

    private string FormatReconnectPill() =>
        _reconnectExhausted
            ? Services.L10n.T("⚠ 재연결 실패", "⚠ Reconnect Failed")
            : $"⚠ RECONNECT #{_reconnectAttempts}/{MaxReconnectAttempts}";

    private void TryAutoReconnect()
    {
        if (_isSleeping || _config.Kind is SourceKind.Empty or SourceKind.Web or SourceKind.Local || string.IsNullOrWhiteSpace(_config.Url))
            return;
        if (_settings.AutoReconnectSeconds <= 0 || _reconnectExhausted)
            return;

        if (_reconnectAttempts >= MaxReconnectAttempts)
        {
            _reconnectExhausted = true;
            SetStatusPill(FormatReconnectPill(), "#DC2626", Services.L10n.T("재연결 한도 초과 — ↻ 버튼으로 수동 재시도", "Reconnect limit reached — click ↻"));
            return;
        }

        // Progressive backoff: attempts 1-3 = base, 4-6 = 2x, 7-9 = 4x (capped at 60s)
        int mult = _reconnectAttempts < 3 ? 1 : (_reconnectAttempts < 6 ? 2 : 4);
        double waitSec = Math.Min(60, Math.Max(1, _settings.AutoReconnectSeconds) * mult);
        if ((DateTime.UtcNow - _lastReconnectAttemptUtc).TotalSeconds < waitSec)
            return;

        _lastReconnectAttemptUtc = DateTime.UtcNow;
        _reconnectAttempts++;
        LoadActiveSource();
    }

    private void SetVuBars(double leftPx, double rightPx)
    {
        VuLeftBar.Height = Math.Max(2, leftPx);
        VuRightBar.Height = Math.Max(2, rightPx);
    }

    private static string FormatSeconds(double sec)
    {
        if (double.IsNaN(sec) || double.IsInfinity(sec) || sec < 0) sec = 0;
        var ts = TimeSpan.FromSeconds(sec);
        return ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
    }

    // ================= UI EVENT HANDLERS =================
    private void SlotNumBtn_Click(object sender, RoutedEventArgs e)
    {
        bool multi = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        AudioToggleRequested?.Invoke(SlotIndex, multi);
    }

    private async void CropBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.WebCropEnabled = !_config.WebCropEnabled;
        UpdateHeaderAndChrome();
        ConfigChanged?.Invoke();
        if (_webInitialized)
            await WebView2SharedEnvironment.ApplyCropAndGainAsync(WebPlayer, _config.WebCropEnabled, _config.VolumeGain);
    }

    private void BackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_webInitialized && WebPlayer.CoreWebView2 != null && WebPlayer.CoreWebView2.CanGoBack)
            WebPlayer.CoreWebView2.GoBack();
    }

    private void SleepBtn_Click(object sender, RoutedEventArgs e)
    {
        _isSleeping = !_isSleeping;
        UpdateHeaderAndChrome();
        LoadActiveSource();
    }

    private void SyncBtn_Click(object sender, RoutedEventArgs e) => SyncToLiveOrReload();
    private void ConfigBtn_Click(object sender, RoutedEventArgs e) => SourceConfigRequested?.Invoke(SlotIndex);
    private void MaxBtn_Click(object sender, RoutedEventArgs e) => MaximizeToggleRequested?.Invoke(SlotIndex);

    // Header Right-Click Context Menu Handlers
    private void CtxSolo_Click(object sender, RoutedEventArgs e) => AudioToggleRequested?.Invoke(SlotIndex, false);
    private void CtxMulti_Click(object sender, RoutedEventArgs e) => AudioToggleRequested?.Invoke(SlotIndex, true);
    private void CtxSync_Click(object sender, RoutedEventArgs e) => SyncToLiveOrReload();
    private void CtxSleep_Click(object sender, RoutedEventArgs e) => SleepBtn_Click(sender, e);
    private void CtxMax_Click(object sender, RoutedEventArgs e) => MaximizeToggleRequested?.Invoke(SlotIndex);
    private void CtxConfig_Click(object sender, RoutedEventArgs e) => SourceConfigRequested?.Invoke(SlotIndex);
    private void CtxCopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_config.Url))
            try { Clipboard.SetText(_config.Url); } catch { }
    }
    private void CtxClearSlot_Click(object sender, RoutedEventArgs e)
    {
        _config.Kind = SourceKind.Empty;
        _config.PlatformLabel = "NONE";
        _config.Url = "";
        _config.Name = $"CH {SlotIndex + 1}";
        _isSleeping = false;
        UpdateHeaderAndChrome();
        LoadActiveSource();
        ConfigChanged?.Invoke();
    }
    private void Placeholder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_settings.HoverLock) { e.Handled = true; return; }
        SourceConfigRequested?.Invoke(SlotIndex);
    }

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.HoverLock) { e.Handled = true; return; }
        if (e.ClickCount == 2)
            MaximizeToggleRequested?.Invoke(SlotIndex);
    }

    private void NameBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _isHeaderDragArmed = false;
        NameBox.SetResourceReference(BackgroundProperty, "InputBgBrush");
        Dispatcher.BeginInvoke(() => NameBox.SelectAll());
    }

    private void NameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        NameBox.Background = Brushes.Transparent;
        var trimmed = NameBox.Text.Trim();
        if (string.IsNullOrEmpty(trimmed)) trimmed = $"CH {SlotIndex + 1}";
        NameBox.Text = trimmed;
        if (_config.Name != trimmed)
        {
            _config.Name = trimmed;
            NameChanged?.Invoke(SlotIndex, trimmed);
        }
    }

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            NameBox.Text = _config.Name;
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void UrlBox_GotFocus(object sender, RoutedEventArgs e)
    {
        _isHeaderDragArmed = false;
        UrlBox.SetResourceReference(BackgroundProperty, "InputBgBrush");
        if (UrlBox.Text == "(소스 미지정)") UrlBox.Text = "";
        Dispatcher.BeginInvoke(() => UrlBox.SelectAll());
    }

    private void UrlBox_LostFocus(object sender, RoutedEventArgs e)
    {
        UrlBox.Background = Brushes.Transparent;
        var val = UrlBox.Text.Trim();
        if (string.IsNullOrEmpty(val))
        {
            UrlBox.Text = string.IsNullOrWhiteSpace(_config.Url) ? "(소스 미지정)" : _config.Url;
            return;
        }
        if (!string.Equals(val, _config.Url, StringComparison.Ordinal))
        {
            _config.Url = val;
            if (val.StartsWith("srt://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Srt; _config.PlatformLabel = "SRT"; }
            else if (val.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Rtmp; _config.PlatformLabel = "RTMP"; }
            else if (val.StartsWith("omt://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Omt; _config.PlatformLabel = "OMT"; }
            else if (val.StartsWith("ndi://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Ndi; _config.PlatformLabel = "NDI"; _config.Url = val["ndi://".Length..]; }
            else if (File.Exists(val)) { _config.Kind = SourceKind.Local; _config.PlatformLabel = "LOCAL"; _config.LocalWatchFolder = Path.GetDirectoryName(val) ?? _config.LocalWatchFolder; }
            else if (val.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || val.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || _config.Kind == SourceKind.Empty)
            {
                _config.Kind = SourceKind.Web;
                _config.PlatformLabel = DetectWebLabel(val);
            }
            _isSleeping = false;
            UpdateHeaderAndChrome();
            LoadActiveSource();
            UrlEdited?.Invoke(SlotIndex, _config.Url);
        }
    }

    private static string DetectWebLabel(string url)
    {
        var low = url.ToLowerInvariant();
        if (low.Contains("youtube.com") || low.Contains("youtu.be")) return "YouTube";
        if (low.Contains("twitch.tv")) return "Twitch";
        if (low.Contains("sooplive") || low.Contains("afreecatv")) return "SOOP";
        if (low.Contains("kick.com")) return "Kick";
        if (low.Contains("x.com") || low.Contains("twitter.com")) return "X";
        if (low.Contains("facebook.com") || low.Contains("fb.watch")) return "Facebook";
        return "Web";
    }

    private void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            UrlBox.Text = string.IsNullOrWhiteSpace(_config.Url) ? "(소스 미지정)" : _config.Url;
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    // Drag & Drop Slot Swap + External Local Video Drop
    private static bool IsInteractiveHeaderChild(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is TextBox or System.Windows.Controls.Primitives.TextBoxBase or Button or ComboBox or Slider)
                return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveHeaderChild(e.OriginalSource as DependencyObject) || IsEditingName)
        {
            _isHeaderDragArmed = false;
            return;
        }
        _isHeaderDragArmed = true;
        _dragStartPoint = e.GetPosition(null);
    }

    private void Header_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isHeaderDragArmed = false;
    }

    private void Header_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isHeaderDragArmed || e.LeftButton != MouseButtonState.Pressed || IsEditingName)
            return;

        if (IsInteractiveHeaderChild(e.OriginalSource as DependencyObject))
        {
            _isHeaderDragArmed = false;
            return;
        }

        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStartPoint.X) > 10 || Math.Abs(pos.Y - _dragStartPoint.Y) > 10)
        {
            _isHeaderDragArmed = false;
            // Defer DoDragDrop out of any focus/layout dispatcher suspension window
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (Mouse.LeftButton == MouseButtonState.Pressed && !IsEditingName)
                {
                    try { DragDrop.DoDragDrop(this, new DataObject("MV_SLOT_INDEX", SlotIndex), DragDropEffects.Move); } catch { }
                }
            });
        }
    }

    private void Slot_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("MV_SLOT_INDEX") || e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void Slot_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("MV_SLOT_INDEX"))
        {
            int fromIndex = (int)e.Data.GetData("MV_SLOT_INDEX");
            if (fromIndex != SlotIndex)
                SlotSwapRequested?.Invoke(fromIndex, SlotIndex);
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            var firstVideo = files?.FirstOrDefault(f => SupportedVideoExts.Contains(Path.GetExtension(f).ToLowerInvariant()));
            if (!string.IsNullOrWhiteSpace(firstVideo))
            {
                LocalFileDropped?.Invoke(SlotIndex, firstVideo);
                e.Handled = true;
            }
        }
    }

    // Local Playback Controls
    private void LocalFileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLocalCombo) return;
        if (LocalFileCombo.SelectedItem is ComboBoxItem item && item.Tag is string path && !string.IsNullOrWhiteSpace(path))
        {
            _config.Url = path;
            _config.LocalWatchFolder = Path.GetDirectoryName(path) ?? _config.LocalWatchFolder;
            UrlBox.Text = path;
            LoadActiveSource();
        }
    }

    private void LocalBrowseBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "재생할 로컬 영상 파일 선택",
            Filter = "영상 파일|*.mp4;*.mov;*.mkv;*.ts;*.m2ts;*.avi;*.webm;*.wmv;*.flv|모든 파일|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            LocalFileDropped?.Invoke(SlotIndex, dlg.FileName);
        }
    }

    private void LocalPlayBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_mpvHost == null) return;
        _mpvHost.SetPaused(!_mpvHost.IsPaused());
    }

    private void LocalLoopBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.LocalLoop = !_config.LocalLoop;
        if (_config.LocalLoop) _config.LocalAutoNext = false;
        _mpvHost?.SetLoop(_config.LocalLoop);
        UpdateHeaderAndChrome();
        ConfigChanged?.Invoke();
    }

    private void LocalAutoNextBtn_Click(object sender, RoutedEventArgs e)
    {
        _config.LocalAutoNext = !_config.LocalAutoNext;
        if (_config.LocalAutoNext)
        {
            _config.LocalLoop = false;
            _mpvHost?.SetLoop(false);
        }
        UpdateHeaderAndChrome();
        ConfigChanged?.Invoke();
    }

    private void LocalAbBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_abLoopA.HasValue)
        {
            _abLoopA = _lastLocalPos;
            _abLoopB = null;
            _mpvHost?.SetAbLoop(_abLoopA, null);
        }
        else if (!_abLoopB.HasValue)
        {
            if (_lastLocalPos > _abLoopA.Value + 0.3)
            {
                _abLoopB = _lastLocalPos;
                _mpvHost?.SetAbLoop(_abLoopA, _abLoopB);
            }
            else
            {
                _abLoopA = null;
                _abLoopB = null;
                _mpvHost?.SetAbLoop(null, null);
            }
        }
        else
        {
            _abLoopA = null;
            _abLoopB = null;
            _mpvHost?.SetAbLoop(null, null);
        }
        UpdateHeaderAndChrome();
    }

    private void AdvanceLocalPlaylist()
    {
        var items = LocalFileCombo.Items.Cast<ComboBoxItem>()
            .Select(i => i.Tag as string)
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .ToList();
        if (items.Count <= 1) return;
        int cur = items.FindIndex(p => string.Equals(p, _config.Url, StringComparison.OrdinalIgnoreCase));
        string next = items[(cur + 1) % items.Count]!;
        _config.Url = next;
        UrlBox.Text = next;
        UpdateHeaderAndChrome();
        LoadActiveSource();
    }

    private void LocalSpeedBtn_Click(object sender, RoutedEventArgs e)
    {
        int cur = Array.FindIndex(SpeedSteps, s => Math.Abs(s - _config.LocalSpeed) < 0.05);
        _config.LocalSpeed = SpeedSteps[(cur + 1) % SpeedSteps.Length];
        _mpvHost?.SetSpeed(_config.LocalSpeed);
        UpdateHeaderAndChrome();
        ConfigChanged?.Invoke();
    }

    private void LocalSeekSlider_DragStart(object sender, MouseButtonEventArgs e) => _isDraggingSeek = true;

    private void LocalSeekSlider_DragEnd(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSeek = false;
        _mpvHost?.SeekAbsolute(LocalSeekSlider.Value);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseAllActiveEvents();
        _pollTimer.Stop();
        _omtEngine?.Dispose();
        _ndiEngine?.Dispose();
        _mpvHost?.Dispose();
        try { WebPlayer.Dispose(); } catch { }
    }
}
