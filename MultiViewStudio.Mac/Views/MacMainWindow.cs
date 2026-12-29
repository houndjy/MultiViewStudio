using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MultiViewStudio.Mac.Controls;
using MultiViewStudio.Mac.Models;
using MultiViewStudio.Mac.Services;

namespace MultiViewStudio.Mac.Views;

public sealed class MacMainWindow : Window
{
    private readonly bool _isSecondary;
    private AppSettings _settings;
    private List<PresetProfile> _presets;
    private PresetProfile _currentPreset;
    private LayoutMode _layout;
    private int? _maximizedIdx;
    private int _targetedIdx;
    private readonly HashSet<int> _activeAudio = new();
    private readonly MacSlotControl[] _slots = new MacSlotControl[9];
    private readonly MacHttpControlServer _httpServer = new();
    private readonly MacSystemMonitorService _sysMon = new();
    private readonly DispatcherTimer _perfTimer;
    private readonly DispatcherTimer _clockTimer;
    private readonly TextBlock _clockText;
    private readonly TextBlock _timerText;
    private readonly Button _timerBtn;
    private string _lastClockStr = string.Empty;
    private string _lastTimerStr = "⏱ 00:00:00";
    private bool _onAirTimerRunning;
    private TimeSpan _onAirElapsed = TimeSpan.Zero;
    private DateTime _onAirLastTickUtc;

    private readonly ComboBox _presetCombo;
    private readonly Button _saveBtn;
    private readonly Button _addPresetBtn;
    private readonly Button _muteBtn;
    private readonly Button _syncBtn;
    private readonly Button _sleepAllBtn;
    private readonly Button _snapBtn;
    private readonly Button _newWinBtn;
    private readonly Border _audioPill;
    private readonly TextBlock _audioText;
    private readonly Border _fsHudBar;
    private readonly TextBlock _fsHudClock;
    private readonly TextBlock _fsHudTimer;
    private readonly TextBlock _fsHudAudio;
    private readonly Button _themeBtn;
    private readonly Button _hoverLockBtn;
    private readonly Button _statsBtn;
    private readonly Button _cleanBtn;
    private readonly Button _fullBtn;
    private readonly Button _pinBtn;
    private readonly Button _settingsBtn;
    private readonly Border _clockPanel;
    private readonly Dictionary<LayoutMode, Button> _layoutBtns = new();
    private readonly Border _topToolbar;
    private readonly Border _footerBar;
    private readonly Grid _gridContainer;
    private readonly TextBlock _statusPerf;
    private readonly TextBlock _statusApi;
    private readonly TextBlock _toastText;
    private bool _suppressPreset;
    private bool _isFullscreen;
    private bool _allSleeping;

    private static string AppVersionTag
    {
        get
        {
            var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"v{v.Major}.{v.Minor}.{v.Build}" : "v1.0.13";
        }
    }

    public MacMainWindow(bool isSecondary = false)
    {
        _isSecondary = isSecondary;
        _settings = MacPresetService.LoadSettings();
        _presets = MacPresetService.LoadPresets();
        _currentPreset = _presets.FirstOrDefault(p => p.Name == _settings.LastPresetName) ?? _presets[0];
        _currentPreset.EnsureNineSlots();
        _layout = NormalizeLayout(_settings.LastLayout);

        Title = isSecondary
            ? $"MultiView Studio {AppVersionTag} (macOS) — 보조 모니터"
            : $"MultiView Studio {AppVersionTag} (macOS) — 3×3 Broadcast Multiviewer";
        Width = 1440;
        Height = 880;
        MinWidth = 860;
        MinHeight = 560;
        Topmost = _settings.AlwaysOnTop;

        ApplyTheme();

        for (int i = 0; i < 9; i++)
        {
            var ctrl = new MacSlotControl { Margin = new Thickness(3) };
            ctrl.AudioToggleRequested += OnAudioToggle;
            ctrl.SourceConfigRequested += OnSourceConfig;
            ctrl.MaximizeToggleRequested += OnMaximizeToggle;
            ctrl.NameChanged += (_, _) => { UpdateAudioPill(); SaveAll(); };
            ctrl.UrlChanged += (_, _) => SaveAll();
            ctrl.ConfigChanged += SaveAll;
            ctrl.SlotTargeted += idx => _targetedIdx = idx;
            ctrl.SleepStateChanged += (idx, sleeping) =>
            {
                if (sleeping && _activeAudio.Remove(idx)) UpdateAudioPill();
                if (!sleeping && _allSleeping) { _allSleeping = false; UpdateToolbarVisuals(); }
            };
            ctrl.SlotCleared += idx => { if (_activeAudio.Remove(idx)) UpdateAudioPill(); };
            ctrl.SnapshotCaptured += (idx, path) => ShowToast(T($"📷 CH {idx + 1} 스냅샷 저장: {Path.GetFileName(path)}", $"📷 CH {idx + 1} snapshot: {Path.GetFileName(path)}"));
            _slots[i] = ctrl;
        }

        // Top Toolbar
        _presetCombo = new ComboBox { Width = 180 };
        _presetCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressPreset) return;
            int sel = _presetCombo.SelectedIndex;
            if (sel >= 0 && sel < _presets.Count && !ReferenceEquals(_presets[sel], _currentPreset))
            {
                var target = _presets[sel];
                // Defer until after Avalonia ComboBox closes its popup and finishes selection transaction
                Dispatcher.UIThread.Post(() => SelectPreset(target, refreshComboItems: false), DispatcherPriority.Background);
            }
        };

        _saveBtn = new Button { Content = "저장" };
        _saveBtn.Click += (_, _) => { SaveAll(); ShowToast(T($"프리셋 '{_currentPreset.Name}' 저장됨", $"Saved preset '{_currentPreset.Name}'")); };

        _addPresetBtn = new Button { Content = "+ 프리셋" };
        _addPresetBtn.Click += (_, _) =>
        {
            var np = new PresetProfile { Name = $"프리셋 {_presets.Count + 1}", Layout = _layout, Slots = _currentPreset.Slots.Select(s => s.Clone()).ToList() };
            np.EnsureNineSlots();
            _presets.Add(np);
            SelectPreset(np);
            SaveAll();
        };

        var layoutBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        foreach (var (lbl, mode) in new[] { ("2×2", LayoutMode.Grid2x2), ("3×3", LayoutMode.Grid3x3), ("2+5", LayoutMode.Top2Bottom5) })
        {
            var b = new Button { Content = lbl, Padding = new Thickness(8, 4) };
            b.Click += (_, _) => SetLayout(mode);
            _layoutBtns[mode] = b;
            layoutBar.Children.Add(b);
        }

        _audioText = new TextBlock { Text = "🔇 전체 음소거", FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _audioPill = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 4), Child = _audioText };

        _muteBtn = new Button { Content = "음소거", Padding = new Thickness(7, 4) };
        _muteBtn.Click += (_, _) => MuteAll();
        _statsBtn = new Button { Content = "통계", Padding = new Thickness(7, 4) };
        _statsBtn.Click += (_, _) => ToggleStats();
        _cleanBtn = new Button { Content = "클린", Padding = new Thickness(7, 4) };
        _cleanBtn.Click += (_, _) => ToggleClean();
        _hoverLockBtn = new Button { Content = _settings.HoverLock ? "🔒 잠금 ON" : "🔓 잠금 OFF", Padding = new Thickness(7, 4) };
        _hoverLockBtn.Click += (_, _) => ToggleHoverLock();
        _fullBtn = new Button { Content = "⛶ 전체", Padding = new Thickness(7, 4) };
        _fullBtn.Click += (_, _) => ToggleFullscreen();
        _syncBtn = new Button { Content = "동기화", Padding = new Thickness(7, 4) };
        _syncBtn.Click += (_, _) => SyncAll();
        _sleepAllBtn = new Button { Content = "⏸ 절전", Padding = new Thickness(7, 4) };
        ToolTip.SetTip(_sleepAllBtn, "모든 슬롯 일괄 절전 / 복귀");
        _sleepAllBtn.Click += (_, _) => ToggleSleepAll();
        _snapBtn = new Button { Content = "📷", Padding = new Thickness(7, 4) };
        ToolTip.SetTip(_snapBtn, "멀티뷰 스냅샷 캡처 (F12)");
        _snapBtn.Click += (_, _) => CaptureGridSnapshot();
        _newWinBtn = new Button { Content = "+ 창", Padding = new Thickness(7, 4) };
        _newWinBtn.Click += (_, _) => new MacMainWindow(isSecondary: true).Show();
        _pinBtn = new Button { Content = "📌", Padding = new Thickness(7, 4) };
        ToolTip.SetTip(_pinBtn, "항상 위에 고정");
        _pinBtn.Click += (_, _) => { _settings.AlwaysOnTop = !_settings.AlwaysOnTop; Topmost = _settings.AlwaysOnTop; UpdateToolbarVisuals(); SaveAll(); };

        _themeBtn = new Button { Content = _settings.IsDarkTheme ? "☀️" : "🌙", FontWeight = FontWeight.SemiBold, Padding = new Thickness(7, 4) };
        ToolTip.SetTip(_themeBtn, "Light / Dark 테마 전환");
        _themeBtn.Click += (_, _) =>
        {
            _settings.IsDarkTheme = !_settings.IsDarkTheme;
            ApplyTheme();
            RefreshSlotFlags();
            SaveAll();
        };

        _settingsBtn = new Button { Content = "⚙ 설정", FontWeight = FontWeight.SemiBold, Padding = new Thickness(7, 4) };
        ToolTip.SetTip(_settingsBtn, "환경 설정");
        _settingsBtn.Click += async (_, _) => await OpenSettingsAsync();

        var leftBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(6), Background = Brush.Parse("#2563EB"), Child = new TextBlock { Text = "MV", Foreground = Brushes.White, FontWeight = FontWeight.Bold, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } },
                new TextBlock { Text = "MultiView", FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) },
                new Border { BorderThickness = new Thickness(1), BorderBrush = Brush.Parse("#475569"), CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Child = new TextBlock { Text = AppVersionTag, FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 10, Opacity = 0.8 } },
                _presetCombo, _saveBtn, _addPresetBtn, layoutBar
            }
        };

        _clockText = new TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm:ss"),
            FontFamily = new FontFamily("Menlo, Consolas, monospace"),
            FontSize = 12.5,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _timerText = new TextBlock
        {
            Text = "⏱ 00:00:00",
            FontFamily = new FontFamily("Menlo, Consolas, monospace"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _timerBtn = new Button
        {
            Content = _timerText,
            MinWidth = 96,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(7, 3)
        };
        ToolTip.SetTip(_timerBtn, "좌클릭: 경과 타이머 시작/일시정지 | 우클릭: 00:00:00 리셋");
        _timerBtn.Click += (_, _) =>
        {
            _onAirTimerRunning = !_onAirTimerRunning;
            _onAirLastTickUtc = DateTime.UtcNow;
            SetAccentState(_timerBtn, _onAirTimerRunning);
        };
        _timerBtn.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Right)
            {
                _onAirTimerRunning = false;
                _onAirElapsed = TimeSpan.Zero;
                _lastTimerStr = "⏱ 00:00:00";
                _timerText.Text = _lastTimerStr;
                SetAccentState(_timerBtn, false);
                e.Handled = true;
            }
        };
        _clockPanel = new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Brush.Parse("#475569"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = _settings.ShowClock,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new TextBlock { Text = "🕒", VerticalAlignment = VerticalAlignment.Center }, _clockText, _timerBtn }
            }
        };

        var rightBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _audioPill, _muteBtn, _hoverLockBtn, _statsBtn, _cleanBtn, _fullBtn, _syncBtn, _sleepAllBtn, _snapBtn, _newWinBtn, _pinBtn, _themeBtn, _settingsBtn }
        };

        var topGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(leftBar, 0);
        Grid.SetColumn(_clockPanel, 1);
        Grid.SetColumn(rightBar, 2);
        topGrid.Children.Add(leftBar);
        topGrid.Children.Add(_clockPanel);
        topGrid.Children.Add(rightBar);
        _topToolbar = new Border { Padding = new Thickness(8, 6), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Brush.Parse("#334155"), Child = topGrid };

        _gridContainer = new Grid { Margin = new Thickness(6) };

        // Status bar
        _statusApi = new TextBlock { Text = "API: HTTP :8090", FontSize = 11, Foreground = Brush.Parse("#22C55E"), Margin = new Thickness(0, 0, 12, 0) };
        _toastText = new TextBlock { Text = "1~9: 오디오 솔로 | Tab: 확대/복귀 | F10: 마우스 잠금 | F11: 전체화면", FontSize = 11, Opacity = 0.75 };
        _statusPerf = new TextBlock { Text = "CPU 0% | RAM 0.0 GB | APP 0.0 Mbps | NET 0.0 Mbps", FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 11, Opacity = 0.75 };
        ToolTip.SetTip(_statusPerf, "APP: 멀티뷰 앱 수신 트래픽 (OMT, 웹 제외)  |  NET: Mac 전체 수신 트래픽");
        var footDock = new DockPanel();
        var footLeft = new StackPanel { Orientation = Orientation.Horizontal, Children = { _statusApi, _toastText } };
        DockPanel.SetDock(footLeft, Dock.Left);
        DockPanel.SetDock(_statusPerf, Dock.Right);
        footDock.Children.Add(footLeft);
        footDock.Children.Add(_statusPerf);
        _footerBar = new Border { Padding = new Thickness(10, 5), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Brush.Parse("#334155"), Child = footDock };

        // Fullscreen floating mini HUD (Clock + On-Air Timer + Audio Tally) — hidden in Clean View
        _fsHudClock = new TextBlock { Text = DateTime.Now.ToString("HH:mm:ss"), FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 12, FontWeight = FontWeight.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        _fsHudTimer = new TextBlock { Text = "⏱ 00:00:00", FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        _fsHudAudio = new TextBlock { Text = "🔇 음소거", FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = Brush.Parse("#22C55E"), VerticalAlignment = VerticalAlignment.Center };
        _fsHudBar = new Border
        {
            IsVisible = false,
            Background = Brush.Parse("#CC0D121D"),
            BorderBrush = Brush.Parse("#334155"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 4),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Spacing = 12,
                Children = { new TextBlock { Text = "🕒", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center }, _fsHudClock, _fsHudTimer, _fsHudAudio }
            }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        Grid.SetRow(_topToolbar, 0);
        Grid.SetRow(_fsHudBar, 1);
        Grid.SetRow(_gridContainer, 2);
        Grid.SetRow(_footerBar, 3);
        root.Children.Add(_topToolbar);
        root.Children.Add(_fsHudBar);
        root.Children.Add(_gridContainer);
        root.Children.Add(_footerBar);
        Content = root;

        _perfTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _perfTimer.Tick += (_, _) =>
        {
            double appMbps = 0;
            for (int i = 0; i < 9; i++) appMbps += _slots[i].GetCurrentNetworkMbps();
            var (c, r, n) = _sysMon.Sample();
            _statusPerf.Text = $"CPU {c:F0}% | RAM {r:F2} GB | APP {appMbps:F1} Mbps | NET {n:F1} Mbps";
        };

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _clockTimer.Tick += (_, _) =>
        {
            var cStr = DateTime.Now.ToString("HH:mm:ss");
            if (cStr != _lastClockStr)
            {
                _lastClockStr = cStr;
                _clockText.Text = cStr;
                _fsHudClock.Text = cStr;
            }
            if (_onAirTimerRunning)
            {
                var now = DateTime.UtcNow;
                _onAirElapsed += now - _onAirLastTickUtc;
                _onAirLastTickUtc = now;
                var tStr = $"⏱ {(int)_onAirElapsed.TotalHours:D2}:{_onAirElapsed.Minutes:D2}:{_onAirElapsed.Seconds:D2}";
                if (tStr != _lastTimerStr)
                {
                    _lastTimerStr = tStr;
                    _timerText.Text = tStr;
                    _fsHudTimer.Text = tStr;
                }
            }
        };

        KeyDown += Window_KeyDown;
        Opened += (_, _) =>
        {
            BindPresets();
            BindAllSlots();
            RebuildGrid();
            ApplyLanguage();
            UpdateToolbarVisuals();
            UpdateAudioPill();
            if (!_isSecondary && _settings.EnableHttpApi) StartHttpApi();
            else _statusApi.Text = "API: OFF";
            _perfTimer.Start();
            _clockTimer.Start();
        };
        Closed += (_, _) =>
        {
            _clockTimer.Stop();
            _perfTimer.Stop();
            _httpServer.Dispose();
            _sysMon.Dispose();
            foreach (var s in _slots) s.Dispose();
            SaveAll();
        };
    }

    private void ApplyTheme()
    {
        if (Application.Current != null)
            Application.Current.RequestedThemeVariant = _settings.IsDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;
        if (_themeBtn != null)
            _themeBtn.Content = _settings.IsDarkTheme ? "☀️" : "🌙";
    }

    private void StartHttpApi()
    {
        _httpServer.OnGetStatusAsync = () => Dispatcher.UIThread.InvokeAsync<object>(() => new
        {
            preset = _currentPreset.Name,
            layout = _layout.ToString(),
            activeAudio = _activeAudio.OrderBy(i => i).Select(i => i + 1).ToArray()
        }).GetTask();
        _httpServer.OnSelectAudio = (idx, multi) => Dispatcher.UIThread.Post(() => OnAudioToggle(idx, multi));
        _httpServer.OnMuteAll = () => Dispatcher.UIThread.Post(MuteAll);
        _httpServer.OnSetLayout = m => Dispatcher.UIThread.Post(() => SetLayout(m));
        _httpServer.OnLoadPreset = name =>
        {
            var tcs = new TaskCompletionSource<bool>();
            Dispatcher.UIThread.Post(() =>
            {
                var found = _presets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (found != null) { SelectPreset(found, refreshComboItems: true); tcs.TrySetResult(true); }
                else tcs.TrySetResult(false);
            });
            return tcs.Task.Wait(1000) && tcs.Task.Result;
        };
        _httpServer.OnSyncAll = () => Dispatcher.UIThread.Post(SyncAll);
        bool ok = _httpServer.Start(_settings.HttpApiPort, _settings.HttpApiKey);
        _statusApi.Text = ok ? $"API: HTTP :{_settings.HttpApiPort}" : "API: PORT ERR";
    }

    private void BindPresets()
    {
        _suppressPreset = true;
        _presetCombo.Items.Clear();
        foreach (var p in _presets) _presetCombo.Items.Add(p.Name);
        _presetCombo.SelectedIndex = Math.Max(0, _presets.IndexOf(_currentPreset));
        _suppressPreset = false;
    }

    private void BindAllSlots()
    {
        _currentPreset.EnsureNineSlots();
        for (int i = 0; i < 9; i++)
            _slots[i].Bind(i, _currentPreset.Slots[i], _settings, _activeAudio.Contains(i), _maximizedIdx == i);
    }

    private static LayoutMode NormalizeLayout(LayoutMode m) => m switch
    {
        LayoutMode.Grid2x2 => LayoutMode.Grid2x2,
        LayoutMode.Grid3x3 => LayoutMode.Grid3x3,
        LayoutMode.Top2Bottom5 or LayoutMode.Top2Bottom4 or LayoutMode.Main1Plus5 or LayoutMode.Main1Plus7 => LayoutMode.Top2Bottom5,
        _ => LayoutMode.Grid2x2
    };

    private void RebuildGrid()
    {
        _gridContainer.Children.Clear();
        _gridContainer.RowDefinitions.Clear();
        _gridContainer.ColumnDefinitions.Clear();

        if (_maximizedIdx is int m)
        {
            AddTracks(1, 1);
            Place(m, 0, 0);
            return;
        }

        _layout = NormalizeLayout(_layout);

        switch (_layout)
        {
            case LayoutMode.Grid2x2:
                AddTracks(2, 2); for (int i = 0; i < 4; i++) Place(i, i / 2, i % 2); break;
            case LayoutMode.Grid3x3:
                AddTracks(3, 3); for (int i = 0; i < 9; i++) Place(i, i / 3, i % 3); break;
            case LayoutMode.Top2Bottom5:
                _gridContainer.RowDefinitions.Add(new RowDefinition(5, GridUnitType.Star));
                _gridContainer.RowDefinitions.Add(new RowDefinition(2, GridUnitType.Star));
                for (int c = 0; c < 10; c++) _gridContainer.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                Place(0, 0, 0, 1, 5); Place(1, 0, 5, 1, 5);
                Place(2, 1, 0, 1, 2); Place(3, 1, 2, 1, 2); Place(4, 1, 4, 1, 2); Place(5, 1, 6, 1, 2); Place(6, 1, 8, 1, 2);
                break;
        }
    }

    private void AddTracks(int r, int c)
    {
        for (int i = 0; i < r; i++) _gridContainer.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
        for (int j = 0; j < c; j++) _gridContainer.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
    }

    private void Place(int idx, int r, int c, int rs = 1, int cs = 1)
    {
        var ctrl = _slots[idx];
        Grid.SetRow(ctrl, r); Grid.SetColumn(ctrl, c);
        Grid.SetRowSpan(ctrl, rs); Grid.SetColumnSpan(ctrl, cs);
        _gridContainer.Children.Add(ctrl);
        ctrl.UpdateFlags(_settings, _activeAudio.Contains(idx), _maximizedIdx == idx);
    }

    private void HandleSlotNumberKey(int idx, bool multi)
    {
        if (idx < 0 || idx >= 9) return;
        if (!multi && _maximizedIdx != null)
        {
            if (_maximizedIdx == idx)
            {
                OnAudioToggle(idx, false);
                return;
            }
            _maximizedIdx = idx;
            _targetedIdx = idx;
            bool audioFollowed = false;
            if (_activeAudio.Count > 0)
            {
                _activeAudio.Clear();
                _activeAudio.Add(idx);
                audioFollowed = true;
            }
            RebuildGrid();
            RefreshSlotFlags();
            UpdateAudioPill();
            ShowToast(audioFollowed
                ? $"CH {idx + 1} ({_currentPreset.Slots[idx].Name}) 확대 + 오디오 전환"
                : $"CH {idx + 1} ({_currentPreset.Slots[idx].Name}) 확대 전환 (음소거 유지)");
            return;
        }
        OnAudioToggle(idx, multi);
    }

    private void ToggleSleepAll()
    {
        _allSleeping = !_allSleeping;
        if (_allSleeping) _activeAudio.Clear();
        RefreshSlotFlags();
        for (int i = 0; i < 9; i++) _slots[i].SetSleeping(_allSleeping);
        UpdateToolbarVisuals();
        UpdateAudioPill();
        ShowToast(_allSleeping ? T("⏸ 모든 슬롯 일괄 절전", "⏸ All slots sleeping") : T("▶ 모든 슬롯 복귀", "▶ All slots resumed"));
    }

    private void CaptureGridSnapshot()
    {
        string tag = _maximizedIdx is int m ? $"CH{m + 1}_{_currentPreset.Slots[m].Name}" : _layout.ToString();
        var path = MacSnapshotService.CaptureControlToPng(_gridContainer, tag);
        ShowToast(!string.IsNullOrEmpty(path)
            ? T($"📷 스냅샷 저장됨: {Path.GetFileName(path)}", $"📷 Snapshot saved: {Path.GetFileName(path)}")
            : T("⚠ 스냅샷 캡처 실패", "⚠ Snapshot capture failed"));
    }

    private void OnAudioToggle(int idx, bool multi)
    {
        if (multi) { if (!_activeAudio.Add(idx)) _activeAudio.Remove(idx); }
        else
        {
            if (_activeAudio.Count == 1 && _activeAudio.Contains(idx)) _activeAudio.Clear();
            else { _activeAudio.Clear(); _activeAudio.Add(idx); }
        }
        RefreshSlotFlags();
        UpdateAudioPill();
    }

    private async void OnSourceConfig(int idx)
    {
        var dlg = new MacSourceDialog(idx, _currentPreset.Slots[idx], _settings);
        var res = await dlg.ShowDialog<bool>(this);
        if (res)
        {
            _currentPreset.Slots[idx] = dlg.ResultConfig;
            _currentPreset.Slots[idx].Index = idx;
            _slots[idx].Bind(idx, _currentPreset.Slots[idx], _settings, _activeAudio.Contains(idx), _maximizedIdx == idx);
            SaveAll();
        }
    }

    private void OnMaximizeToggle(int idx)
    {
        _maximizedIdx = _maximizedIdx == idx ? null : idx;
        RebuildGrid();
        UpdateToolbarVisuals();
    }

    private string T(string ko, string en) => string.Equals(_settings.Language, "en", StringComparison.OrdinalIgnoreCase) ? en : ko;

    private void ApplyLanguage()
    {
        _saveBtn.Content = T("저장", "Save");
        _addPresetBtn.Content = T("+ 프리셋", "+ Preset");
        _muteBtn.Content = T("음소거", "Mute");
        _statsBtn.Content = T("통계", "Stats");
        _cleanBtn.Content = T("클린", "Clean");
        _fullBtn.Content = T("⛶ 전체", "⛶ Full");
        _syncBtn.Content = T("동기화", "Sync");
        _sleepAllBtn.Content = _allSleeping ? T("▶ 복귀", "▶ Wake") : T("⏸ 절전", "⏸ Sleep");
        _newWinBtn.Content = T("+ 창", "+ Win");
        _settingsBtn.Content = T("⚙ 설정", "⚙ Set");
        UpdateToolbarVisuals();
        UpdateAudioPill();
    }

    private static int GetVisibleCount(LayoutMode m) => NormalizeLayout(m) switch
    {
        LayoutMode.Grid2x2 => 4,
        LayoutMode.Top2Bottom5 => 7,
        _ => 9
    };

    private void SetLayout(LayoutMode m)
    {
        _layout = NormalizeLayout(m);
        _maximizedIdx = null;
        int visible = GetVisibleCount(_layout);
        if (_activeAudio.RemoveWhere(i => i >= visible) > 0)
        {
            for (int i = visible; i < 9; i++)
                _slots[i].UpdateFlags(_settings, false, false);
        }
        RebuildGrid();
        UpdateToolbarVisuals();
        UpdateAudioPill();
        SaveAll();
    }
    private void SelectPreset(PresetProfile p, bool refreshComboItems = true)
    {
        _currentPreset = p;
        _currentPreset.EnsureNineSlots();
        _layout = NormalizeLayout(p.Layout);
        _maximizedIdx = null;
        _allSleeping = false;
        int visible = GetVisibleCount(_layout);
        _activeAudio.RemoveWhere(i => i >= visible);
        if (refreshComboItems)
        {
            BindPresets();
        }
        else
        {
            _suppressPreset = true;
            _presetCombo.SelectedIndex = Math.Max(0, _presets.IndexOf(_currentPreset));
            _suppressPreset = false;
        }
        RebuildGrid();
        BindAllSlots();
        UpdateToolbarVisuals();
        UpdateAudioPill();
        SaveAll();
        ShowToast(T($"프리셋 불러오기: {_currentPreset.Name}", $"Loaded preset: {_currentPreset.Name}"));
    }
    private void MuteAll() { _activeAudio.Clear(); RefreshSlotFlags(); UpdateAudioPill(); }
    private void SyncAll() { foreach (var s in _slots) s.SyncOrReload(); ShowToast("모든 라이브 스트림 동기화 실행"); }
    private void RefreshSlotFlags()
    {
        for (int i = 0; i < 9; i++) _slots[i].UpdateFlags(_settings, _activeAudio.Contains(i), _maximizedIdx == i);
        UpdateToolbarVisuals();
    }

    private async Task OpenSettingsAsync()
    {
        var dlg = new MacSettingsDialog(_settings, _currentPreset, _presets.Count > 1);
        var ok = await dlg.ShowDialog<bool>(this);
        if (ok)
        {
            bool omtPrefChanged = _settings.PreferOmtPreviewStream != dlg.ResultSettings.PreferOmtPreviewStream;
            _settings = dlg.ResultSettings;
            _clockPanel.IsVisible = _settings.ShowClock;
            if (!_isSecondary)
            {
                if (_settings.EnableHttpApi) StartHttpApi();
                else { _httpServer.Stop(); _statusApi.Text = "API: OFF"; }
            }
            if (omtPrefChanged)
            {
                for (int i = 0; i < 9; i++)
                {
                    if (_currentPreset.Slots[i].Kind == SourceKind.Omt)
                        _currentPreset.Slots[i].OmtPreviewQuality = _settings.PreferOmtPreviewStream;
                }
            }
            if (!string.IsNullOrWhiteSpace(dlg.RenamedCurrentPreset) &&
                !_presets.Any(p => !ReferenceEquals(p, _currentPreset) && p.Name.Equals(dlg.RenamedCurrentPreset, StringComparison.OrdinalIgnoreCase)))
            {
                _currentPreset.Name = dlg.RenamedCurrentPreset;
                BindPresets();
            }
            if (dlg.DeleteCurrentPresetRequested && _presets.Count > 1)
            {
                _presets.Remove(_currentPreset);
                SelectPreset(_presets[0], refreshComboItems: true);
            }
            else if (dlg.ImportedPreset != null)
            {
                _presets.Add(dlg.ImportedPreset);
                SelectPreset(dlg.ImportedPreset, refreshComboItems: true);
            }
            else
            {
                ApplyLanguage();
                RefreshSlotFlags();
                if (omtPrefChanged)
                {
                    for (int i = 0; i < 9; i++)
                        _slots[i].ReloadOmtIfActive();
                }
                SaveAll();
            }
            ShowToast(T("환경 설정이 적용되었습니다", "Settings applied"));
        }
    }

    private void UpdateToolbarVisuals()
    {
        foreach (var kv in _layoutBtns)
            SetAccentState(kv.Value, _maximizedIdx == null && _layout == kv.Key);

        _clockPanel.IsVisible = _settings.ShowClock;
        _fsHudBar.IsVisible = _isFullscreen && _settings.ShowClock && !_settings.CleanView;
        SetAccentState(_timerBtn, _onAirTimerRunning);
        SetAccentState(_statsBtn, _settings.ShowStatsOverlay);
        SetAccentState(_cleanBtn, _settings.CleanView);
        _hoverLockBtn.Content = _settings.HoverLock ? T("🔒 잠금 ON", "🔒 Lock ON") : T("🔓 잠금 OFF", "🔓 Lock OFF");
        SetAccentState(_hoverLockBtn, _settings.HoverLock);
        SetAccentState(_fullBtn, _isFullscreen);
        _sleepAllBtn.Content = _allSleeping ? T("▶ 복귀", "▶ Wake") : T("⏸ 절전", "⏸ Sleep");
        SetAccentState(_sleepAllBtn, _allSleeping);
        SetAccentState(_pinBtn, _settings.AlwaysOnTop);
    }
    private void ShowToast(string msg) => _toastText.Text = msg;

    private void UpdateAudioPill()
    {
        if (_activeAudio.Count == 0)
        {
            _audioText.Text = T("🔇 전체 음소거", "🔇 All Muted");
            _audioPill.BorderBrush = Brush.Parse("#475569");
            _fsHudAudio.Text = _audioText.Text;
            _fsHudAudio.Foreground = Brush.Parse("#94A3B8");
        }
        else if (_activeAudio.Count == 1)
        {
            int idx = _activeAudio.First();
            _audioText.Text = $"🔊 CH {idx + 1}: {_currentPreset.Slots[idx].Name}";
            _audioPill.BorderBrush = Brush.Parse("#22C55E");
            _fsHudAudio.Text = _audioText.Text;
            _fsHudAudio.Foreground = Brush.Parse("#22C55E");
        }
        else
        {
            _audioText.Text = T($"🔊 멀티: CH {string.Join(", ", _activeAudio.OrderBy(x => x).Select(x => x + 1))}", $"🔊 Multi: CH {string.Join(", ", _activeAudio.OrderBy(x => x).Select(x => x + 1))}");
            _audioPill.BorderBrush = Brush.Parse("#22C55E");
            _fsHudAudio.Text = _audioText.Text;
            _fsHudAudio.Foreground = Brush.Parse("#22C55E");
        }
    }

    private void SaveAll()
    {
        if (_isSecondary) return;
        _settings.LastLayout = _layout;
        _settings.LastPresetName = _currentPreset.Name;
        _currentPreset.Layout = _layout;
        MacPresetService.SaveSettings(_settings);
        MacPresetService.SavePresets(_presets);
    }

    private void SetAccentState(Button btn, bool active)
    {
        if (active)
        {
            btn.Background = Brush.Parse("#2563EB");
            btn.Foreground = Brushes.White;
        }
        else
        {
            bool dark = _settings.IsDarkTheme;
            btn.Background = Brush.Parse(dark ? "#202A3E" : "#E2E8F0");
            btn.Foreground = Brush.Parse(dark ? "#EEF2F8" : "#0F172A");
        }
    }

    private void ToggleStats()
    {
        _settings.ShowStatsOverlay = !_settings.ShowStatsOverlay;
        RefreshSlotFlags();
        SaveAll();
        ShowToast(_settings.ShowStatsOverlay ? "상세 통계 오버레이 ON (F9)" : "상세 통계 오버레이 OFF");
    }

    private void ToggleClean()
    {
        _settings.CleanView = !_settings.CleanView;
        RefreshSlotFlags();
        SaveAll();
        ShowToast(_settings.CleanView ? "클린뷰 ON (H 키로 복귀)" : "클린뷰 OFF");
    }

    private void ToggleHoverLock()
    {
        _settings.HoverLock = !_settings.HoverLock;
        RefreshSlotFlags();
        SaveAll();
        ShowToast(_settings.HoverLock ? "🔒 마우스 오버/클릭 잠금 ON (F10 해제)" : "🔓 마우스 오버/클릭 잠금 OFF");
    }

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        _topToolbar.IsVisible = !_isFullscreen;
        _footerBar.IsVisible = !_isFullscreen;
        _gridContainer.Margin = _isFullscreen ? new Thickness(0) : new Thickness(6);
        WindowState = _isFullscreen ? WindowState.FullScreen : WindowState.Normal;
        UpdateToolbarVisuals();
    }

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_slots.Any(s => s.IsEditingText)) return;
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None)
        {
            if (_maximizedIdx != null) _maximizedIdx = null;
            else _maximizedIdx = _targetedIdx;
            RebuildGrid();
            UpdateToolbarVisuals();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F9) { ToggleStats(); e.Handled = true; return; }
        if (e.Key == Key.F10) { ToggleHoverLock(); e.Handled = true; return; }
        if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; return; }
        if (e.Key == Key.F12) { CaptureGridSnapshot(); e.Handled = true; return; }
        if (e.Key == Key.Escape)
        {
            if (_maximizedIdx != null) { _maximizedIdx = null; RebuildGrid(); UpdateToolbarVisuals(); e.Handled = true; return; }
            if (_isFullscreen) { ToggleFullscreen(); e.Handled = true; return; }
        }
        if (e.Key == Key.M) { MuteAll(); e.Handled = true; return; }
        if (e.Key == Key.H) { ToggleClean(); e.Handled = true; return; }

        int idx = e.Key switch
        {
            >= Key.D1 and <= Key.D9 => (int)(e.Key - Key.D1),
            >= Key.NumPad1 and <= Key.NumPad9 => (int)(e.Key - Key.NumPad1),
            _ => -1
        };
        if (idx >= 0)
        {
            HandleSlotNumberKey(idx, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }
    }
}
