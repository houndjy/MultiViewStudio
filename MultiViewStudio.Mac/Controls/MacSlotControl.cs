using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MultiViewStudio.Mac.Engines;
using MultiViewStudio.Mac.Models;
using MultiViewStudio.Mac.Services;

namespace MultiViewStudio.Mac.Controls;

public sealed class MacSlotControl : UserControl, IDisposable
{
    private static readonly string[] VideoExts = { ".mp4", ".mov", ".mkv", ".webm", ".m4v", ".ts" };
    private static readonly double[] SpeedSteps = { 0.5, 1.0, 1.5, 2.0 };

    private SlotConfig _config = new();
    private AppSettings _settings = new();
    private bool _isAudioActive;
    private bool _isMaximized;
    private bool _isSleeping;
    private bool _localPaused;
    private bool _suppressLocalCombo;
    private string? _lastLocalDropdownKey;

    private readonly Border _outerBorder;
    private readonly Border _headerBar;
    private readonly Button _numBtn;
    private readonly Border _platformBadge;
    private readonly TextBlock _platformText;
    private readonly TextBox _nameBox;
    private readonly TextBox _urlBox;
    private readonly Button _backBtn;
    private readonly Button _audioBtn;
    private readonly Button _cropBtn;
    private readonly Button _sleepBtn;
    private readonly Button _maxBtn;

    private readonly MacWkWebViewHost _webHost;
    private readonly Image _omtImage;
    private readonly MacOmtEngine _omtEngine;
    private readonly MacLibMpvEngine _libMpvEngine;
    private bool _usingInProcessMpv;
    private MacMpvSession? _mpvSession;
    private int _tickCount;
    private int _reconnectAttempts;
    private DateTime _lastLoadUtc = DateTime.MinValue;
    private DateTime _lastReconnectUtc = DateTime.MinValue;
    private DateTime _blackStartUtc = DateTime.MinValue;
    private bool _blackAlerted;
    private string? _urlOnFocus;
    private readonly Border _placeholder;
    private readonly TextBlock _placeholderTitle;
    private readonly TextBlock _placeholderSub;

    private readonly Border _vuPanel;
    private readonly Border _vuLeftBar;
    private readonly Border _vuRightBar;
    private readonly Border _statsStrip;
    private readonly Border _statusPill;
    private readonly TextBlock _statusPillText;
    private readonly TextBlock _statsText;

    private readonly Border _localBar;
    private readonly ComboBox _localCombo;
    private readonly Button _localPlayBtn;
    private readonly Button _localLoopBtn;
    private readonly Button _localSpeedBtn;
    private readonly Slider _localSeek;

    private readonly DispatcherTimer _timer;
    private bool _disposed;

    public int SlotIndex { get; private set; }
    public SlotConfig Config => _config;
    public bool IsEditingText => _nameBox.IsFocused || _urlBox.IsFocused;

    public event Action<int, bool>? AudioToggleRequested;
    public event Action<int>? SourceConfigRequested;
    public event Action<int>? MaximizeToggleRequested;
    public event Action<int, string>? NameChanged;
    public event Action<int, string>? UrlChanged;
    public event Action<int>? SlotTargeted;
    public event Action<int, bool>? SleepStateChanged;
    public event Action<int>? SlotCleared;
    public event Action<int, string>? SnapshotCaptured;
    public event Action? ConfigChanged;

    public MacSlotControl()
    {
        PointerEntered += (_, _) => { if (!_settings.HoverLock) SlotTargeted?.Invoke(SlotIndex); };
        PointerPressed += (_, _) => { if (!_settings.HoverLock) SlotTargeted?.Invoke(SlotIndex); };
        _numBtn = new Button { Content = "1", Width = 26, Height = 26, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Bold, FontSize = 12 };
        _numBtn.Click += (_, _) => AudioToggleRequested?.Invoke(SlotIndex, false);

        _platformText = new TextBlock { Text = "NONE", Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeight.Bold };
        _platformBadge = new Border { Background = Brush.Parse("#475569"), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 2), Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Child = _platformText };

        _nameBox = new TextBox { Text = "CH 1", FontSize = 12, FontWeight = FontWeight.Bold, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(2, 0), MinHeight = 18 };
        _nameBox.LostFocus += (_, _) =>
        {
            var t = _nameBox.Text?.Trim();
            if (string.IsNullOrEmpty(t)) t = $"CH {SlotIndex + 1}";
            _nameBox.Text = t;
            if (_config.Name != t) { _config.Name = t; NameChanged?.Invoke(SlotIndex, t); }
        };
        _nameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus(); };

        _urlBox = new TextBox { Text = "(소스 미지정)", FontSize = 10, FontFamily = new FontFamily("Menlo, Consolas, monospace"), Opacity = 0.72, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(2, 0), MinHeight = 16 };
        _urlBox.GotFocus += (_, _) =>
        {
            if (_urlBox.Text == "(소스 미지정)") _urlBox.Text = "";
            _urlOnFocus = _urlBox.Text ?? "";
        };
        _urlBox.LostFocus += (_, _) =>
        {
            var v = _urlBox.Text?.Trim() ?? "";
            var orig = (_urlOnFocus ?? "").Trim();
            _urlOnFocus = null;
            if (string.IsNullOrEmpty(v) || v == "(소스 미지정)" || string.Equals(v, orig, StringComparison.Ordinal))
            {
                _urlBox.Text = string.IsNullOrWhiteSpace(_config.Url) ? "(소스 미지정)" : MacUrlSanitizer.Sanitize(_config.Url);
                return;
            }
            if (!string.Equals(v, _config.Url, StringComparison.Ordinal))
            {
                _config.Url = v;
                if (v.StartsWith("omt://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Omt; _config.PlatformLabel = "OMT"; }
                else if (v.StartsWith("srt://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Srt; _config.PlatformLabel = "SRT"; }
                else if (v.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase)) { _config.Kind = SourceKind.Rtmp; _config.PlatformLabel = "RTMP"; }
                else if (v.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) && (v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    _config.Kind = SourceKind.Hls;
                    _config.PlatformLabel = "HLS";
                }
                else if (File.Exists(v)) { _config.Kind = SourceKind.Local; _config.PlatformLabel = "LOCAL"; _config.LocalWatchFolder = Path.GetDirectoryName(v) ?? ""; }
                else if (v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || _config.Kind == SourceKind.Empty)
                {
                    _config.Kind = SourceKind.Web;
                    _config.PlatformLabel = DetectWebLabel(v);
                }
                _isSleeping = false;
                UpdateChrome();
                LoadSource();
                UrlChanged?.Invoke(SlotIndex, v);
            }
        };
        _urlBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            else if (e.Key == Key.Escape)
            {
                var safe = string.IsNullOrWhiteSpace(_config.Url) ? "(소스 미지정)" : MacUrlSanitizer.Sanitize(_config.Url);
                _urlOnFocus = safe;
                _urlBox.Text = safe;
                TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
            }
        };

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _nameBox, _urlBox } };

        _backBtn = MakeMiniBtn("◀", "뒤로가기");
        _backBtn.Click += (_, _) => _webHost?.GoBack();

        _audioBtn = MakeMiniBtn("🔇", "오디오 솔로");
        _audioBtn.Click += (_, _) => AudioToggleRequested?.Invoke(SlotIndex, false);

        _cropBtn = MakeMiniBtn("✂", "웹 UI 크롭 토글");
        _cropBtn.Click += (_, _) =>
        {
            _config.WebCropEnabled = !_config.WebCropEnabled;
            _webHost?.SetAudioAndCrop(_isAudioActive, _config.VolumeGain, _config.WebCropEnabled, _settings.HoverLock);
            UpdateChrome();
            ConfigChanged?.Invoke();
        };

        _sleepBtn = MakeMiniBtn("⏸", "슬롯 절전 일시중지");
        _sleepBtn.Click += (_, _) => ToggleSlotSleep();

        var syncBtn = MakeMiniBtn("↻", "동기화/새로고침");
        syncBtn.Click += (_, _) => SyncOrReload();

        var cfgBtn = MakeMiniBtn("⚙", "소스 설정");
        cfgBtn.Click += (_, _) => SourceConfigRequested?.Invoke(SlotIndex);

        _maxBtn = MakeMiniBtn("⛶", "확대 / 복귀");
        _maxBtn.Click += (_, _) => MaximizeToggleRequested?.Invoke(SlotIndex);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { _backBtn, _audioBtn, _cropBtn, _sleepBtn, syncBtn, cfgBtn, _maxBtn } };
        var leftStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _numBtn, _platformBadge } };

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(leftStack, Dock.Left);
        DockPanel.SetDock(rightBtns, Dock.Right);
        headerDock.Children.Add(leftStack);
        headerDock.Children.Add(rightBtns);
        headerDock.Children.Add(titleStack);

        var ctxSolo = new MenuItem { Header = "🔊 오디오 솔로" }; ctxSolo.Click += (_, _) => AudioToggleRequested?.Invoke(SlotIndex, false);
        var ctxMulti = new MenuItem { Header = "🎧 동시 청취 토글" }; ctxMulti.Click += (_, _) => AudioToggleRequested?.Invoke(SlotIndex, true);
        var ctxSync = new MenuItem { Header = "↻ 동기화 / 새로고침" }; ctxSync.Click += (_, _) => SyncOrReload();
        var ctxSleep = new MenuItem { Header = "⏸ 절전 / 재개" }; ctxSleep.Click += (_, _) => ToggleSlotSleep();
        var ctxMax = new MenuItem { Header = "⛶ 확대 / 복귀" }; ctxMax.Click += (_, _) => MaximizeToggleRequested?.Invoke(SlotIndex);
        var ctxSnap = new MenuItem { Header = "📷 슬롯 스냅샷 저장" }; ctxSnap.Click += (_, _) =>
        {
            var path = MacSnapshotService.CaptureControlToPng(this, $"CH{SlotIndex + 1}_{_config.Name}");
            if (!string.IsNullOrEmpty(path)) SnapshotCaptured?.Invoke(SlotIndex, path);
        };
        var ctxCfg = new MenuItem { Header = "⚙ 소스 설정..." }; ctxCfg.Click += (_, _) => SourceConfigRequested?.Invoke(SlotIndex);
        var ctxCopy = new MenuItem { Header = "📋 주소 복사" }; ctxCopy.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_config.Url))
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.Clipboard != null) try { await top.Clipboard.SetTextAsync(MacUrlSanitizer.Sanitize(_config.Url)); } catch { }
            }
        };
        var ctxClear = new MenuItem { Header = "🗑 슬롯 비우기" }; ctxClear.Click += (_, _) =>
        {
            _config.Kind = SourceKind.Empty;
            _config.PlatformLabel = "NONE";
            _config.Url = "";
            _config.Name = $"CH {SlotIndex + 1}";
            _isSleeping = false;
            _isAudioActive = false;
            UpdateChrome();
            LoadSource();
            SlotCleared?.Invoke(SlotIndex);
            ConfigChanged?.Invoke();
        };
        var ctxMenu = new ContextMenu
        {
            Items = { ctxSolo, ctxMulti, new Separator(), ctxSync, ctxSleep, ctxMax, ctxSnap, new Separator(), ctxCfg, ctxCopy, ctxClear }
        };

        _headerBar = new Border { Padding = new Thickness(6, 4), BorderThickness = new Thickness(0, 0, 0, 1), ContextMenu = ctxMenu, Child = headerDock };

        // Media viewport
        _webHost = new MacWkWebViewHost { IsVisible = false };
        _omtImage = new Image { Stretch = Stretch.Uniform, IsVisible = false };
        RenderOptions.SetBitmapInterpolationMode(_omtImage, BitmapInterpolationMode.HighQuality);
        _omtEngine = new MacOmtEngine(_omtImage);
        _libMpvEngine = new MacLibMpvEngine(_omtImage);

        _placeholderTitle = new TextBlock { Text = "소스를 설정하세요", Foreground = Brush.Parse("#DCE4F0"), FontSize = 13, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        _placeholderSub = new TextBlock { Text = "클릭하거나 ⚙ 버튼으로 웹·OMT·SRT·RTMP·로컬 영상을 연결하세요", Foreground = Brush.Parse("#7C8BA1"), FontSize = 11, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(8, 4, 8, 0) };
        _placeholder = new Border
        {
            Background = Brush.Parse("#0C1018"),
            Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { _placeholderTitle, _placeholderSub } }
        };
        _placeholder.PointerPressed += (_, e) =>
        {
            if (e.ClickCount == 2) MaximizeToggleRequested?.Invoke(SlotIndex);
            else SourceConfigRequested?.Invoke(SlotIndex);
        };

        var videoStack = new Grid { Background = Brush.Parse("#07090D"), Children = { _webHost, _omtImage, _placeholder } };

        // VU Meter
        var vuBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(Color.Parse("#22C55E"), 0),
                new GradientStop(Color.Parse("#EAB308"), 0.72),
                new GradientStop(Color.Parse("#EF4444"), 0.96)
            }
        };
        _vuLeftBar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = 3, Background = vuBrush };
        _vuRightBar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = 3, Background = vuBrush };
        var vuGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,2,*") };
        var lTrack = new Grid { Background = Brush.Parse("#161D2B"), Children = { _vuLeftBar } };
        var rTrack = new Grid { Background = Brush.Parse("#161D2B"), Children = { _vuRightBar } };
        Grid.SetColumn(lTrack, 0);
        Grid.SetColumn(rTrack, 2);
        vuGrid.Children.Add(lTrack);
        vuGrid.Children.Add(rTrack);
        _vuPanel = new Border { Width = 12, Background = Brush.Parse("#0B0E14"), Padding = new Thickness(2, 4), Child = vuGrid };

        var bodyGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(videoStack, 0);
        Grid.SetColumn(_vuPanel, 1);
        bodyGrid.Children.Add(videoStack);
        bodyGrid.Children.Add(_vuPanel);

        // Stats strip
        _statusPillText = new TextBlock { Text = "IDLE", Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeight.Bold };
        _statusPill = new Border { Background = Brush.Parse("#475569"), CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 1), Margin = new Thickness(0, 0, 6, 0), Child = _statusPillText };
        _statsText = new TextBlock { Text = "대기 중", Foreground = Brush.Parse("#94A3B8"), FontSize = 10, FontFamily = new FontFamily("Menlo, Consolas, monospace"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var statsDock = new DockPanel();
        DockPanel.SetDock(_statusPill, Dock.Left);
        statsDock.Children.Add(_statusPill);
        statsDock.Children.Add(_statsText);
        _statsStrip = new Border { Background = Brush.Parse("#101520"), Padding = new Thickness(6, 2), Child = statsDock };

        // Local video bar (dropdown + playback controls)
        _localCombo = new ComboBox { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Stretch };
        _localCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressLocalCombo) return;
            if (_localCombo.SelectedItem is ComboBoxItem item && item.Tag is string path && File.Exists(path))
            {
                _config.Url = path;
                _urlBox.Text = path;
                LoadSource();
            }
        };
        _localLoopBtn = MakeMiniBtn("🔁", "반복 재생");
        _localLoopBtn.Click += (_, _) => { _config.LocalLoop = !_config.LocalLoop; _webHost.SetLocalPlayback(loop: _config.LocalLoop); UpdateChrome(); ConfigChanged?.Invoke(); };
        _localSpeedBtn = MakeMiniBtn("1.0x", "배속 변경");
        _localSpeedBtn.Click += (_, _) =>
        {
            int cur = Array.FindIndex(SpeedSteps, s => Math.Abs(s - _config.LocalSpeed) < 0.05);
            _config.LocalSpeed = SpeedSteps[(cur + 1) % SpeedSteps.Length];
            _webHost.SetLocalPlayback(speed: _config.LocalSpeed);
            UpdateChrome();
            ConfigChanged?.Invoke();
        };
        var browseBtn = MakeMiniBtn("📁", "로컬 영상 선택");
        browseBtn.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider == null) return;
            var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "로컬 영상 파일 선택", AllowMultiple = false });
            var file = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(file))
            {
                _config.Kind = SourceKind.Local;
                _config.PlatformLabel = "LOCAL";
                _config.Url = file;
                _config.LocalWatchFolder = Path.GetDirectoryName(file) ?? "";
                UpdateChrome();
                LoadSource();
                UrlChanged?.Invoke(SlotIndex, file);
            }
        };

        var localRow1 = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 4) };
        var localRightBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Margin = new Thickness(4, 0, 0, 0), Children = { _localLoopBtn, _localSpeedBtn, browseBtn } };
        DockPanel.SetDock(localRightBtns, Dock.Right);
        localRow1.Children.Add(localRightBtns);
        localRow1.Children.Add(_localCombo);

        _localPlayBtn = MakeMiniBtn("⏸", "재생/일시정지");
        _localPlayBtn.Click += (_, _) =>
        {
            _localPaused = !_localPaused;
            _localPlayBtn.Content = _localPaused ? "▶" : "⏸";
            _webHost.SetLocalPlayback(paused: _localPaused);
        };
        _localSeek = new Slider { Minimum = 0, Maximum = 100, Value = 0, VerticalAlignment = VerticalAlignment.Center };
        _localSeek.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty && _localSeek.IsPointerOver)
                _webHost.SetLocalPlayback(seekRatio: _localSeek.Value / 100.0);
        };
        var localRow2 = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_localPlayBtn, Dock.Left);
        localRow2.Children.Add(_localPlayBtn);
        localRow2.Children.Add(_localSeek);

        _localBar = new Border
        {
            IsVisible = false,
            Padding = new Thickness(6, 4),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new StackPanel { Children = { localRow1, localRow2 } }
        };

        var rootGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        Grid.SetRow(_headerBar, 0);
        Grid.SetRow(bodyGrid, 1);
        Grid.SetRow(_statsStrip, 2);
        Grid.SetRow(_localBar, 3);
        rootGrid.Children.Add(_headerBar);
        rootGrid.Children.Add(bodyGrid);
        rootGrid.Children.Add(_statsStrip);
        rootGrid.Children.Add(_localBar);

        _outerBorder = new Border
        {
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = rootGrid
        };

        Content = _outerBorder;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += Timer_Tick;
        _timer.Start();
    }

    private static Button MakeMiniBtn(string text, string tip)
    {
        var b = new Button { Content = text, FontSize = 11, Padding = new Thickness(5, 2), MinWidth = 24, MinHeight = 22 };
        ToolTip.SetTip(b, tip);
        return b;
    }

    public void Bind(int index, SlotConfig cfg, AppSettings settings, bool isAudioActive, bool isMaximized)
    {
        SlotIndex = index;
        _config = cfg;
        _settings = settings;
        _isAudioActive = isAudioActive;
        _isMaximized = isMaximized;
        _isSleeping = false;
        _lastLocalDropdownKey = null;
        UpdateChrome();
        LoadSource();
    }

    private void ToggleSlotSleep()
    {
        _isSleeping = !_isSleeping;
        if (_isSleeping) _isAudioActive = false;
        UpdateChrome();
        LoadSource();
        SleepStateChanged?.Invoke(SlotIndex, _isSleeping);
    }

    public void ReloadOmtIfActive()
    {
        if (!_isSleeping && _config.Kind == SourceKind.Omt && !string.IsNullOrWhiteSpace(_config.Url))
            LoadSource();
    }

    public void SetSleeping(bool sleep)
    {
        if (_config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url)) return;
        if (_isSleeping == sleep) return;
        _isSleeping = sleep;
        if (sleep) _isAudioActive = false;
        UpdateChrome();
        LoadSource();
    }

    public double GetCurrentNetworkMbps()
    {
        if (_isSleeping || _config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url)) return 0;
        if (_config.Kind == SourceKind.Omt) return _omtEngine.CurrentMbps;
        if (_usingInProcessMpv && _config.Kind is SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls)
            return _libMpvEngine.CurrentMbps;
        return 0;
    }

    public void UpdateFlags(AppSettings settings, bool isAudioActive, bool isMaximized)
    {
        _settings = settings;
        _isAudioActive = isAudioActive;
        _isMaximized = isMaximized;
        UpdateChrome();
        _webHost.SetAudioAndCrop(_isAudioActive, _config.VolumeGain, _config.WebCropEnabled, _settings.HoverLock);
        _omtEngine.SetAudioState(_isAudioActive, _config.VolumeGain);
        if (_config.Kind is SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls)
        {
            if (_usingInProcessMpv)
                _libMpvEngine.SetAudioState(_isAudioActive, _config.VolumeGain);
            else
                MacMpvHelper.SendAudioState(_mpvSession, !_isAudioActive, _config.VolumeGain);
        }
    }

    private void UpdateChrome()
    {
        bool dark = _settings.IsDarkTheme;
        _headerBar.Background = Brush.Parse(dark ? "#1A2130" : "#FFFFFF");
        _headerBar.BorderBrush = Brush.Parse(dark ? "#283244" : "#CFD8E5");
        _localBar.Background = _headerBar.Background;
        _localBar.BorderBrush = _headerBar.BorderBrush;
        _outerBorder.BorderBrush = _isAudioActive ? Brush.Parse("#22C55E") : Brush.Parse(dark ? "#283244" : "#CFD8E5");

        _numBtn.Content = (SlotIndex + 1).ToString();
        _numBtn.Background = _isAudioActive ? Brush.Parse("#22C55E") : Brush.Parse(dark ? "#202938" : "#F1F5F9");
        _numBtn.Foreground = _isAudioActive ? Brushes.White : Brush.Parse(dark ? "#EEF2F8" : "#0F172A");

        _platformText.Text = _config.PlatformLabel;
        try { _platformBadge.Background = Brush.Parse(_config.GetBadgeHex()); } catch { }

        if (!_nameBox.IsFocused) _nameBox.Text = _config.Name;
        if (!_urlBox.IsFocused) _urlBox.Text = string.IsNullOrWhiteSpace(_config.Url) ? "(소스 미지정)" : MacUrlSanitizer.Sanitize(_config.Url);

        _headerBar.IsVisible = !_settings.CleanView;
        _statsStrip.IsVisible = _settings.ShowStatsOverlay;
        _vuPanel.IsVisible = _settings.ShowVuMeters;

        _backBtn.IsVisible = _config.Kind == SourceKind.Web;
        _cropBtn.IsVisible = _config.Kind == SourceKind.Web;
        _audioBtn.Content = _isAudioActive ? $"🔊 {_config.VolumeGain}%" : "🔇";
        _sleepBtn.Content = _isSleeping ? "▶" : "⏸";
        _maxBtn.Content = _isMaximized ? "↙" : "⛶";
        _localBar.IsVisible = _config.Kind == SourceKind.Local;

        if (_config.Kind == SourceKind.Local)
        {
            _localSpeedBtn.Content = $"{(_config.LocalSpeed > 0 ? _config.LocalSpeed : 1.0):0.0}x";
            PopulateLocalDropdown();
        }
    }

    private void PopulateLocalDropdown()
    {
        string dir = _config.LocalWatchFolder;
        if (string.IsNullOrWhiteSpace(dir) && !string.IsNullOrWhiteSpace(_config.Url))
            dir = Path.GetDirectoryName(_config.Url) ?? "";
        string cacheKey = $"{dir}|{_config.Url}";
        if (string.Equals(_lastLocalDropdownKey, cacheKey, StringComparison.OrdinalIgnoreCase) && _localCombo.Items.Count > 0)
            return;
        _lastLocalDropdownKey = cacheKey;

        _suppressLocalCombo = true;
        try
        {
            _localCombo.Items.Clear();

            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                foreach (var f in Directory.EnumerateFiles(dir).Where(x => VideoExts.Contains(Path.GetExtension(x).ToLowerInvariant())).OrderBy(Path.GetFileName))
                {
                    var item = new ComboBoxItem { Content = Path.GetFileName(f), Tag = f };
                    _localCombo.Items.Add(item);
                    if (string.Equals(f, _config.Url, StringComparison.OrdinalIgnoreCase))
                        _localCombo.SelectedItem = item;
                }
            }
        }
        finally { _suppressLocalCombo = false; }
    }

    public void LoadSource()
    {
        MacMpvHelper.StopSession(ref _mpvSession);
        _libMpvEngine.Stop();
        _usingInProcessMpv = false;
        _omtEngine.Stop();
        _omtImage.IsVisible = false;
        _blackStartUtc = DateTime.MinValue;
        _blackAlerted = false;
        if (_isSleeping || _config.Kind is not (SourceKind.Web or SourceKind.Local) || string.IsNullOrWhiteSpace(_config.Url))
        {
            _webHost.Unload();
            _webHost.IsVisible = false;
        }
        _reconnectAttempts = 0;
        _lastLoadUtc = DateTime.UtcNow;

        if (_isSleeping)
        {
            _placeholder.IsVisible = true;
            _placeholderTitle.Text = "슬롯 일시중지 (절전 모드)";
            _placeholderSub.Text = "헤더의 ▶ 버튼을 눌러 다시 재생하세요.";
            SetStatus("SLEEP", "#64748B", "절전 중");
            return;
        }

        if (_config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url))
        {
            _placeholder.IsVisible = true;
            _placeholderTitle.Text = "소스를 설정하세요";
            _placeholderSub.Text = "클릭하거나 ⚙ 버튼으로 웹·OMT·SRT·RTMP·로컬 영상을 연결하세요";
            SetStatus("IDLE", "#475569", "대기 중");
            return;
        }

        switch (_config.Kind)
        {
            case SourceKind.Web:
                _placeholder.IsVisible = false;
                _webHost.IsVisible = true;
                _webHost.SetAudioAndCrop(_isAudioActive, _config.VolumeGain, _config.WebCropEnabled, _settings.HoverLock);
                _webHost.Navigate(_config.Url);
                SetStatus("● LIVE", "#DC2626", $"{_config.PlatformLabel} · WKWebView");
                break;

            case SourceKind.Local:
                _placeholder.IsVisible = false;
                _localPaused = false;
                _localPlayBtn.Content = "⏸";
                _webHost.IsVisible = true;
                _webHost.SetAudioAndCrop(_isAudioActive, _config.VolumeGain, false, _settings.HoverLock);
                _webHost.LoadLocalVideo(_config.Url, _config.LocalLoop, _config.LocalSpeed);
                SetStatus("▶ LOCAL", "#DB2777", "VideoToolbox HTML5 로컬 재생");
                break;

            case SourceKind.Omt:
                _placeholder.IsVisible = false;
                _omtImage.IsVisible = true;
                _omtEngine.SetAudioState(_isAudioActive, _config.VolumeGain);
                _omtEngine.Start(_config.Url, _config.OmtPreviewQuality);
                SetStatus("⚡ OMT", "#0891B2", _config.OmtPreviewQuality ? "OMT Preview 연결 중..." : "OMT HQ 연결 중...");
                break;

            case SourceKind.Ndi:
                _placeholder.IsVisible = true;
                _placeholderTitle.Text = "NDI (Windows 전용 소스)";
                _placeholderSub.Text = "macOS에서는 OMT · SRT · RTMP · 웹 소스를 사용할 수 있습니다.";
                SetStatus("NDI", "#64748B", "macOS 미지원 (Windows 전용)");
                break;

            case SourceKind.Srt:
            case SourceKind.Rtmp:
            case SourceKind.Hls:
                // Prefer in-process libmpv.2.dylib (renders directly inside this slot via VideoToolbox)
                if (MacLibMpvEngine.IsAvailable && _libMpvEngine.Start(_config, _isAudioActive, _config.VolumeGain))
                {
                    _usingInProcessMpv = true;
                    _placeholder.IsVisible = false;
                    _omtImage.IsVisible = true;
                    SetStatus(_config.PlatformLabel, "#10B981", "libmpv (내장) 연결 중...");
                    break;
                }

                // Fallback to external mpv CLI if libmpv.2.dylib is unavailable
                _placeholder.IsVisible = true;
                var mpv = MacMpvHelper.FindMpvBinary();
                if (mpv != null)
                {
                    string launchUrl = MacMpvHelper.BuildStreamUrl(_config);
                    _mpvSession = MacMpvHelper.LaunchExternalMpvPlayer(launchUrl, _config.Name, !_isAudioActive, _config.VolumeGain);
                    _placeholderTitle.Text = $"{_config.PlatformLabel} mpv 플레이어 실행됨";
                    _placeholderSub.Text = MacUrlSanitizer.Sanitize(launchUrl);
                    SetStatus("● LIVE", "#10B981", "mpv VideoToolbox (외부 창)");
                }
                else
                {
                    _placeholderTitle.Text = $"{_config.PlatformLabel} 수신 준비";
                    _placeholderSub.Text = "Mac 터미널에서 'brew install mpv' 설치 후 슬롯 내장 재생이 활성화됩니다.";
                    SetStatus(_config.PlatformLabel, "#F59E0B", "mpv 필요 (brew install mpv)");
                }
                break;
        }
    }

    public void SyncOrReload()
    {
        if (_config.Kind == SourceKind.Web) _webHost.ReloadOrSyncLive();
        else LoadSource();
    }

    private void SetStatus(string pill, string hex, string stats)
    {
        _statusPillText.Text = pill;
        try { _statusPill.Background = Brush.Parse(hex); } catch { }
        _statsText.Text = stats;
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (_disposed || _isSleeping || _config.Kind == SourceKind.Empty || string.IsNullOrWhiteSpace(_config.Url))
        {
            _vuLeftBar.Height = 2;
            _vuRightBar.Height = 2;
            return;
        }

        _tickCount++;
        double maxH = Math.Max(20, _vuPanel.Bounds.Height - 10);
        bool isBlackNow = false;
        if (_config.Kind == SourceKind.Omt)
        {
            double l = Math.Clamp((_omtEngine.PeakLeftDb + 60.0) / 60.0, 0.02, 1.0);
            double r = Math.Clamp((_omtEngine.PeakRightDb + 60.0) / 60.0, 0.02, 1.0);
            _vuLeftBar.Height = l * maxH;
            _vuRightBar.Height = r * maxH;
            if (_omtEngine.IsConnected)
            {
                _reconnectAttempts = 0;
                SetStatus("⚡ OMT", "#0891B2", _omtEngine.StatsText);
                isBlackNow = _config.EnableBlackAlert && _omtEngine.IsCurrentFrameBlack;
            }
            else if ((DateTime.UtcNow - _lastLoadUtc).TotalSeconds < 6.0)
            {
                SetStatus("⚡ OMT", "#0891B2", "OMT 연결 중...");
            }
            else
            {
                SetStatus("⚠ OFFLINE", "#DC2626", _omtEngine.StatsText);
                TryAutoReconnect();
            }
        }
        else if (_config.Kind is SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls)
        {
            if (_usingInProcessMpv)
            {
                if (_libMpvEngine.IsConnected)
                {
                    _reconnectAttempts = 0;
                    SetStatus("● LIVE", "#10B981", _libMpvEngine.StatsText);
                    isBlackNow = _config.EnableBlackAlert && _libMpvEngine.IsCurrentFrameBlack;
                }
                else if ((DateTime.UtcNow - _lastLoadUtc).TotalSeconds < 6.0)
                {
                    SetStatus(_config.PlatformLabel, "#0EA5E9", "libmpv 연결 중...");
                }
                else
                {
                    SetStatus("⚠ OFFLINE", "#DC2626", "연결 끊김 — 자동 재연결");
                    TryAutoReconnect();
                }
                // Flat clean indicator bar (no fake random VU)
                double level = _isAudioActive && _libMpvEngine.IsConnected ? 0.14 : 0.02;
                _vuLeftBar.Height = level * maxH;
                _vuRightBar.Height = level * maxH;
            }
            else if (_mpvSession != null && _mpvSession.Process.HasExited)
            {
                MacMpvHelper.StopSession(ref _mpvSession);
                _placeholderTitle.Text = $"{_config.PlatformLabel} mpv 종료됨";
                SetStatus("⚠ OFFLINE", "#DC2626", "연결 끊김 — ↻ 또는 자동 재연결");
                _vuLeftBar.Height = 2;
                _vuRightBar.Height = 2;
                TryAutoReconnect();
            }
            else if (_mpvSession != null)
            {
                _reconnectAttempts = 0;
                _vuLeftBar.Height = 2;
                _vuRightBar.Height = 2;
            }
        }
        else if (_config.Kind is SourceKind.Web or SourceKind.Local)
        {
            // Periodically re-apply audio mute/gain, crop, and hover-lock JS so newly loaded pages stay in sync
            if (_tickCount % 5 == 0)
                _webHost.SyncPeriodicState();

            // WKWebView does not expose real OS audio peaks; show a steady subtle indicator instead of fake random bars
            double indicator = _isAudioActive ? 0.14 : 0.02;
            _vuLeftBar.Height = indicator * maxH;
            _vuRightBar.Height = indicator * maxH;
        }

        if (isBlackNow)
        {
            if (_blackStartUtc == DateTime.MinValue) _blackStartUtc = DateTime.UtcNow;
            if ((DateTime.UtcNow - _blackStartUtc).TotalSeconds >= 3.0)
            {
                SetStatus("⚠ BLACK", "#DC2626", "블랙 화면 감지");
                _outerBorder.BorderBrush = Brush.Parse("#EF4444");
                if (!_blackAlerted)
                {
                    _blackAlerted = true;
                    if (_settings.AutoSnapshotOnBlack)
                    {
                        var path = MacSnapshotService.CaptureControlToPng(this, $"CH{SlotIndex + 1}_{_config.Name}_BLACK");
                        if (!string.IsNullOrEmpty(path)) SnapshotCaptured?.Invoke(SlotIndex, path);
                    }
                }
            }
        }
        else
        {
            if (_blackAlerted)
            {
                _blackAlerted = false;
                _outerBorder.BorderBrush = _isAudioActive ? Brush.Parse("#22C55E") : Brush.Parse(_settings.IsDarkTheme ? "#283244" : "#CFD8E5");
            }
            _blackStartUtc = DateTime.MinValue;
        }
    }

    private void TryAutoReconnect()
    {
        if (_settings.AutoReconnectSeconds <= 0 || _reconnectAttempts >= 10) return;
        int mult = _reconnectAttempts < 3 ? 1 : (_reconnectAttempts < 6 ? 2 : 4);
        double waitSec = Math.Min(60, Math.Max(1, _settings.AutoReconnectSeconds) * mult);
        if ((DateTime.UtcNow - _lastReconnectUtc).TotalSeconds < waitSec) return;
        _lastReconnectUtc = DateTime.UtcNow;
        _reconnectAttempts++;
        int savedAttempt = _reconnectAttempts;
        LoadSource();
        _reconnectAttempts = savedAttempt;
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        MacMpvHelper.StopSession(ref _mpvSession);
        _libMpvEngine.Dispose();
        _omtEngine.Dispose();
        _webHost.Unload();
    }
}
