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
    private bool _webInitialized;
    private bool _isAudioActive;
    private bool _isMaximized;
    private bool _isSleeping;
    private bool _isDraggingSeek;
    private bool _suppressLocalCombo;
    private bool _isHeaderDragArmed;
    private Point _dragStartPoint;

    private readonly DispatcherTimer _pollTimer;
    private long _lastFrameCount;
    private DateTime _lastFrameChangeUtc = DateTime.UtcNow;
    private DateTime _lastReconnectAttemptUtc = DateTime.MinValue;
    private DateTime _silenceStartUtc = DateTime.MinValue;
    private readonly Random _rng = new();
    private bool _disposed;

    public int SlotIndex { get; private set; }
    public SlotConfig Config => _config;
    public bool IsEditingName => NameBox.IsKeyboardFocusWithin || UrlBox.IsKeyboardFocusWithin;

    public event Action<int, bool>? AudioToggleRequested;
    public event Action<int>? SourceConfigRequested;
    public event Action<int>? MaximizeToggleRequested;
    public event Action<int, int>? SlotSwapRequested;
    public event Action<int, string>? NameChanged;
    public event Action<int, string>? UrlEdited;
    public event Action<int, string>? LocalFileDropped;
    public event Action<int, string, int>? WebShortcutReceived;
    public event Action<int>? SlotTargeted;

    public MultiviewSlotControl()
    {
        InitializeComponent();
        MouseEnter += (_, _) => SlotTargeted?.Invoke(SlotIndex);
        PreviewMouseDown += (_, _) => SlotTargeted?.Invoke(SlotIndex);
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _pollTimer.Tick += PollTimer_Tick;
        _pollTimer.Start();
    }

    public void Bind(int slotIndex, SlotConfig config, AppSettings settings, bool isAudioActive, bool isMaximized)
    {
        SlotIndex = slotIndex;
        _config = config;
        _settings = settings;
        _isAudioActive = isAudioActive;
        _isMaximized = isMaximized;

        UpdateHeaderAndChrome();
        LoadActiveSource();
    }

    public void UpdateViewFlags(AppSettings settings, bool isAudioActive, bool isMaximized)
    {
        _settings = settings;
        _isAudioActive = isAudioActive;
        _isMaximized = isMaximized;

        UpdateHeaderAndChrome();
        ApplyAudioState();
        _mpvHost?.ApplySettings(settings);
    }

    private void UpdateHeaderAndChrome()
    {
        SlotNumBtn.Content = (SlotIndex + 1).ToString();
        if (!NameBox.IsKeyboardFocusWithin)
            NameBox.Text = _config.Name;

        if (!UrlBox.IsKeyboardFocusWithin)
            UrlBox.Text = string.IsNullOrWhiteSpace(_config.Url) ? "(소스 미지정)" : _config.Url;
        UrlBox.ToolTip = string.IsNullOrWhiteSpace(_config.Url) ? "클릭하여 주소 입력" : _config.Url;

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
            LocalSpeedBtn.Content = $"{(_config.LocalSpeed > 0 ? _config.LocalSpeed : 1.0):0.0}x";
            PopulateLocalDropdown();
        }
    }

    private void PopulateLocalDropdown()
    {
        _suppressLocalCombo = true;
        try
        {
            LocalFileCombo.Items.Clear();
            string folder = _config.LocalWatchFolder;
            if (string.IsNullOrWhiteSpace(folder) && !string.IsNullOrWhiteSpace(_config.Url))
                folder = Path.GetDirectoryName(_config.Url) ?? "";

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
            OmtImage.Visibility = Visibility.Collapsed;
        }
        if (_config.Kind is not (SourceKind.Srt or SourceKind.Rtmp or SourceKind.Local))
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
            _omtEngine?.Stop();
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
            PlaceholderTitle.Text = "슬롯 일시중지 (절전 모드)";
            PlaceholderSub.Text = "CPU/GPU 리소스를 절약 중입니다. 헤더의 ▶ 버튼을 눌러 다시 재생하세요.";
            SetStatusPill("SLEEP", "#64748B", "절전 중");
            return;
        }

        if (_config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url))
        {
            PlaceholderPanel.Visibility = Visibility.Visible;
            PlaceholderTitle.Text = _config.Kind == SourceKind.Empty ? "소스를 설정하세요" : $"{_config.PlatformLabel} 주소가 비어 있습니다";
            PlaceholderSub.Text = _config.Kind == SourceKind.Local
                ? "하단 📁 버튼을 누르거나 탐색기에서 영상 파일을 이 슬롯으로 드래그 앤 드롭하세요"
                : "클릭하거나 우측 상단 ⚙ 버튼으로 스트림 주소 또는 OMT 소스를 선택하세요";
            SetStatusPill("IDLE", "#475569", "대기 중");
            return;
        }

        PlaceholderPanel.Visibility = Visibility.Collapsed;
        _lastFrameCount = 0;
        _lastFrameChangeUtc = DateTime.UtcNow;

        switch (_config.Kind)
        {
            case SourceKind.Web:
                WebPlayer.Visibility = Visibility.Visible;
                SetStatusPill("LIVE", "#DC2626", "WebView2 로딩 중...");
                await LoadWebAsync(_config.Url);
                break;

            case SourceKind.Omt:
                OmtImage.Visibility = Visibility.Visible;
                _omtEngine ??= new OmtVideoEngine(OmtImage);
                _omtEngine.SetAudioState(_isAudioActive, _config.VolumeGain, _settings.AudioOutputDeviceId);
                _omtEngine.Start(_config.Url, _config.OmtPreviewQuality || _settings.PreferOmtPreviewStream, _settings.AudioOutputDeviceId);
                SetStatusPill("OMT", "#0891B2", "OMT 수신 연결 중...");
                break;

            case SourceKind.Srt:
            case SourceKind.Rtmp:
            case SourceKind.Local:
                MpvContainer.Visibility = Visibility.Visible;
                if (_mpvHost == null)
                {
                    _mpvHost = new MpvHostControl();
                    _mpvHost.VideoDoubleClicked += () => Dispatcher.Invoke(() => MaximizeToggleRequested?.Invoke(SlotIndex));
                    _mpvHost.VideoInteracted += () => Dispatcher.Invoke(() => SlotTargeted?.Invoke(SlotIndex));
                    MpvContainer.Content = _mpvHost;
                }
                _mpvHost.SetAudioState(_isAudioActive, _config.VolumeGain);
                _mpvHost.Load(_config, _settings);
                SetStatusPill(_config.Kind == SourceKind.Local ? "LOCAL" : _config.PlatformLabel,
                    _config.Kind == SourceKind.Local ? "#DB2777" : "#10B981",
                    "디코더 연결 중...");
                break;
        }
    }

    private async Task LoadWebAsync(string rawUrl)
    {
        try
        {
            if (!_webInitialized)
            {
                var env = await WebView2SharedEnvironment.GetOrCreateAsync(_settings.PreferEmbeddedWebView2);
                await WebPlayer.EnsureCoreWebView2Async(env);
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
                                Dispatcher.Invoke(() => SlotTargeted?.Invoke(SlotIndex));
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

                // Keep slot URL display and config synced when navigating inside the slot
                WebPlayer.CoreWebView2.SourceChanged += (_, _) =>
                {
                    var currentUri = WebPlayer.Source?.ToString();
                    if (!string.IsNullOrWhiteSpace(currentUri) &&
                        !currentUri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                    {
                        Dispatcher.Invoke(() =>
                        {
                            _config.Url = currentUri;
                            if (!UrlBox.IsKeyboardFocusWithin)
                                UrlBox.Text = currentUri;
                            UrlBox.ToolTip = currentUri;
                        });
                    }
                };

                WebPlayer.CoreWebView2.NavigationCompleted += async (_, _) =>
                {
                    await WebView2SharedEnvironment.ApplyCropAndGainAsync(WebPlayer, _config.WebCropEnabled, _config.VolumeGain);
                    if (_config.WebCropEnabled)
                    {
                        await Task.Delay(1500);
                        await WebView2SharedEnvironment.ApplyCropAndGainAsync(WebPlayer, _config.WebCropEnabled, _config.VolumeGain);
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
        else if (_mpvHost != null)
        {
            _mpvHost.SetAudioState(_isAudioActive, _config.VolumeGain);
        }
    }

    public async void SyncToLiveOrReload()
    {
        if (_config.Kind == SourceKind.Web && _webInitialized)
        {
            await WebView2SharedEnvironment.SyncLiveAsync(WebPlayer);
        }
        else if (_config.Kind is SourceKind.Srt or SourceKind.Rtmp or SourceKind.Omt)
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

    private void PollTimer_Tick(object? sender, EventArgs e)
    {
        if (_disposed || _isSleeping || _config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url))
        {
            SetVuBars(0, 0);
            return;
        }

        double vuHeight = Math.Max(20, VuMeterPanel.ActualHeight - 10);
        bool alertTriggered = false;

        if (_config.Kind == SourceKind.Omt && _omtEngine != null)
        {
            double lNorm = Math.Clamp((_omtEngine.PeakLeftDb + 60.0) / 60.0, 0, 1);
            double rNorm = Math.Clamp((_omtEngine.PeakRightDb + 60.0) / 60.0, 0, 1);
            SetVuBars(lNorm * vuHeight, rNorm * vuHeight);

            if (_omtEngine.IsConnected)
            {
                SetStatusPill("⚡ OMT", "#0891B2", _omtEngine.StatsText);
                if (_omtEngine.ReceivedVideoFrames != _lastFrameCount)
                {
                    _lastFrameCount = _omtEngine.ReceivedVideoFrames;
                    _lastFrameChangeUtc = DateTime.UtcNow;
                }
                else if (_settings.EnableFreezeAlert && (DateTime.UtcNow - _lastFrameChangeUtc).TotalSeconds > 5)
                {
                    alertTriggered = true;
                    SetStatusPill("⚠ FREEZE", "#DC2626", "OMT 프레임 정지 감지");
                }

                if (_settings.SilenceAlertThresholdDb < 0 && _omtEngine.PeakLeftDb <= _settings.SilenceAlertThresholdDb)
                {
                    if (_silenceStartUtc == DateTime.MinValue) _silenceStartUtc = DateTime.UtcNow;
                    if ((DateTime.UtcNow - _silenceStartUtc).TotalSeconds >= _settings.SilenceAlertDurationSec)
                    {
                        alertTriggered = true;
                        SetStatusPill("⚠ SILENCE", "#D97706", $"무음 감지 ({_omtEngine.PeakLeftDb:F0} dB)");
                    }
                }
                else
                {
                    _silenceStartUtc = DateTime.MinValue;
                }
            }
            else
            {
                alertTriggered = true;
                SetStatusPill("⚠ OFFLINE", "#DC2626", _omtEngine.StatsText);
                TryAutoReconnect();
            }
        }
        else if (_config.Kind is SourceKind.Srt or SourceKind.Rtmp or SourceKind.Local && _mpvHost != null)
        {
            var (pos, dur, idle, paused, stats, frames) = _mpvHost.PollStats();
            if (_config.Kind == SourceKind.Local)
            {
                LocalPlayBtn.Content = paused ? "▶" : "⏸";
                if (!_isDraggingSeek && dur > 0)
                {
                    LocalSeekSlider.Maximum = dur;
                    LocalSeekSlider.Value = Math.Clamp(pos, 0, dur);
                }
                LocalTimeText.Text = $"{FormatSeconds(pos)} / {FormatSeconds(dur)}";
                SetStatusPill(paused ? "⏸ PAUSE" : "▶ PLAY", "#DB2777", stats);
                if (!idle && !paused)
                {
                    var (al, ar) = Services.ProcessAudioMeterService.GetAppPeak(_settings.AudioOutputDeviceId);
                    if (_isAudioActive && (al > 0.002f || ar > 0.002f))
                        SetVuBars(Math.Clamp(al * 1.4, 0.04, 1.0) * vuHeight, Math.Clamp(ar * 1.4, 0.04, 1.0) * vuHeight);
                    else
                    {
                        double simLvl = 0.28 + _rng.NextDouble() * 0.38;
                        SetVuBars(simLvl * vuHeight, Math.Clamp(simLvl + (_rng.NextDouble() * 0.1 - 0.05), 0, 1) * vuHeight);
                    }
                }
                else SetVuBars(0, 0);
            }
            else
            {
                if (idle)
                {
                    alertTriggered = true;
                    SetStatusPill("⚠ RECONNECT", "#DC2626", "스트림 끊김 — 자동 재연결 대기");
                    SetVuBars(0, 0);
                    TryAutoReconnect();
                }
                else
                {
                    SetStatusPill("● LIVE", "#10B981", stats);
                    var (al, ar) = Services.ProcessAudioMeterService.GetAppPeak(_settings.AudioOutputDeviceId);
                    if (_isAudioActive && (al > 0.002f || ar > 0.002f))
                        SetVuBars(Math.Clamp(al * 1.4, 0.04, 1.0) * vuHeight, Math.Clamp(ar * 1.4, 0.04, 1.0) * vuHeight);
                    else
                    {
                        double simLvl = 0.25 + _rng.NextDouble() * 0.42;
                        SetVuBars(simLvl * vuHeight, Math.Clamp(simLvl + (_rng.NextDouble() * 0.1 - 0.05), 0, 1) * vuHeight);
                    }
                    if (frames != _lastFrameCount)
                    {
                        _lastFrameCount = frames;
                        _lastFrameChangeUtc = DateTime.UtcNow;
                    }
                    else if (_settings.EnableFreezeAlert && (DateTime.UtcNow - _lastFrameChangeUtc).TotalSeconds > 6)
                    {
                        alertTriggered = true;
                        SetStatusPill("⚠ FREEZE", "#DC2626", "영상 멈춤 감지");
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
                if (_isAudioActive && (wl > 0.002f || wr > 0.002f))
                    SetVuBars(Math.Clamp(wl * 1.4, 0.05, 1.0) * vuHeight, Math.Clamp(wr * 1.4, 0.05, 1.0) * vuHeight);
                else
                {
                    double lvl = 0.30 + _rng.NextDouble() * 0.45;
                    SetVuBars(lvl * vuHeight, Math.Clamp(lvl + (_rng.NextDouble() * 0.1 - 0.05), 0, 1) * vuHeight);
                }
            }
            else
            {
                SetVuBars(2, 2);
            }
            SetStatusPill("● LIVE", "#DC2626", $"{_config.PlatformLabel} · WebView2" + (_config.WebCropEnabled ? " · Crop ON" : ""));
        }

        if (alertTriggered && !_isAudioActive)
        {
            OuterBorder.BorderBrush = (Brush)FindResource("DangerBrush");
        }
        else if (!_isAudioActive)
        {
            OuterBorder.BorderBrush = (Brush)FindResource("BorderBrushTheme");
        }
    }

    private void TryAutoReconnect()
    {
        if (_settings.AutoReconnectSeconds <= 0) return;
        if ((DateTime.UtcNow - _lastReconnectAttemptUtc).TotalSeconds < _settings.AutoReconnectSeconds) return;
        _lastReconnectAttemptUtc = DateTime.UtcNow;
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
    private void Placeholder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => SourceConfigRequested?.Invoke(SlotIndex);

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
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
            if (_config.Kind == SourceKind.Empty)
            {
                if (val.StartsWith("srt://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Srt; _config.PlatformLabel = "SRT"; }
                else if (val.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Rtmp; _config.PlatformLabel = "RTMP"; }
                else if (val.StartsWith("omt://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Omt; _config.PlatformLabel = "OMT"; }
                else if (File.Exists(val)) { _config.Kind = SourceKind.Local; _config.PlatformLabel = "LOCAL"; }
                else { _config.Kind = SourceKind.Web; _config.PlatformLabel = "Web"; }
            }
            _isSleeping = false;
            UpdateHeaderAndChrome();
            LoadActiveSource();
            UrlEdited?.Invoke(SlotIndex, val);
        }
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
        _mpvHost?.SetLoop(_config.LocalLoop);
        UpdateHeaderAndChrome();
    }

    private void LocalSpeedBtn_Click(object sender, RoutedEventArgs e)
    {
        int cur = Array.FindIndex(SpeedSteps, s => Math.Abs(s - _config.LocalSpeed) < 0.05);
        _config.LocalSpeed = SpeedSteps[(cur + 1) % SpeedSteps.Length];
        _mpvHost?.SetSpeed(_config.LocalSpeed);
        UpdateHeaderAndChrome();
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
        _pollTimer.Stop();
        _omtEngine?.Dispose();
        _mpvHost?.Dispose();
        try { WebPlayer.Dispose(); } catch { }
    }
}
