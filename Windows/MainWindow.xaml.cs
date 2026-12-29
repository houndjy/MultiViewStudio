using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MultiViewStudio.Controls;
using MultiViewStudio.Models;
using MultiViewStudio.Services;

namespace MultiViewStudio.Windows;

public partial class MainWindow : Window
{
    private AppSettings _settings;
    private List<PresetProfile> _presets;
    private PresetProfile _currentPreset;
    private LayoutMode _layout;
    private int? _maximizedSlotIndex;
    private int _targetedSlotIndex;
    private readonly HashSet<int> _activeAudioSlots = new();
    private readonly MultiviewSlotControl[] _slotControls = new MultiviewSlotControl[9];

    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly HttpControlServer _httpServer = new();
    private readonly SystemMonitorService _sysMonitor = new();
    private readonly DispatcherTimer _perfTimer;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _toastTimer;
    private bool _onAirTimerRunning;
    private TimeSpan _onAirElapsed = TimeSpan.Zero;
    private DateTime _onAirLastTickUtc;
    private string _updateReleaseUrl = string.Empty;
    private bool _suppressPresetChange;
    private bool _isFullscreen;
    private bool _allSleeping;
    private WindowState _prevWindowState = WindowState.Normal;
    private readonly bool _isSecondary;
    private readonly string _windowInstanceId = Guid.NewGuid().ToString("N");
    private readonly List<MainWindow> _secondaryWindows = new();
    private FullscreenHudWindow? _fullscreenHud;
    private bool _sessionClearedForClose;

    public MainWindow(bool isSecondary = false)
    {
        _isSecondary = isSecondary;
        InitializeComponent();
        var verTag = UpdateCheckerService.CurrentVersionTag;
        VersionBadgeText.Text = verTag;
        Title = _isSecondary
            ? $"MultiView Studio {verTag} — 보조 모니터 창"
            : $"MultiView Studio {verTag} — 3×3 Broadcast Multiviewer";

        _settings = PresetService.LoadSettings();
        L10n.Lang = _settings.Language;
        _presets = PresetService.LoadPresets();
        _currentPreset = _presets.FirstOrDefault(p => p.Name == _settings.LastPresetName) ?? _presets[0];
        _currentPreset.EnsureNineSlots();
        _layout = NormalizeLayout(_settings.LastLayout);
        Topmost = _settings.AlwaysOnTop;

        // Create 9 persistent slot controls so switching layouts doesn't drop running streams
        for (int i = 0; i < 9; i++)
        {
            var ctrl = new MultiviewSlotControl(_windowInstanceId) { Margin = new Thickness(3) };
            ctrl.AudioToggleRequested += OnSlotAudioToggle;
            ctrl.SourceConfigRequested += OnSlotConfigRequested;
            ctrl.MaximizeToggleRequested += OnSlotMaximizeToggle;
            ctrl.SlotSwapRequested += OnSlotSwapRequested;
            ctrl.NameChanged += OnSlotNameChanged;
            ctrl.UrlEdited += OnSlotUrlEdited;
            ctrl.LocalFileDropped += OnLocalFileDropped;
            ctrl.WebShortcutReceived += OnWebShortcutReceived;
            ctrl.SlotTargeted += idx => _targetedSlotIndex = idx;
            ctrl.SleepStateChanged += OnSlotSleepStateChanged;
            ctrl.SlotCleared += OnSlotCleared;
            ctrl.SnapshotCaptured += (idx, path) => ShowToast(L10n.T($"📷 CH {idx + 1} 스냅샷 저장: {Path.GetFileName(path)}", $"📷 CH {idx + 1} snapshot saved: {Path.GetFileName(path)}"));
            ctrl.ConfigChanged += () => { if (!_isSecondary) SaveState(); };
            _slotControls[i] = ctrl;
        }

        _perfTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        _perfTimer.Tick += (_, _) =>
        {
            double slotNetMbps = 0;
            double localDiskMbps = 0;
            bool hasNdi = false;
            for (int i = 0; i < 9; i++)
            {
                slotNetMbps += _slotControls[i].GetCurrentNetworkMbps();
                localDiskMbps += _slotControls[i].GetLocalDiskReadMbps();
                if (_slotControls[i].HasActiveNdi) hasNdi = true;
            }
            var (cpu, ram, appMbps, netMbps) = _sysMonitor.SampleDetailed(slotNetMbps, localDiskMbps, hasNdi);
            StatusPerf.Text = $"CPU {cpu:F0}%  |  RAM {ram:F2} GB  |  APP {appMbps:F1} Mbps  |  NET {netMbps:F1} Mbps";
        };

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _clockTimer.Tick += (_, _) =>
        {
            var clockStr = DateTime.Now.ToString("HH:mm:ss");
            if (ClockText.Text != clockStr) ClockText.Text = clockStr;
            if (_onAirTimerRunning)
            {
                var now = DateTime.UtcNow;
                _onAirElapsed += now - _onAirLastTickUtc;
                _onAirLastTickUtc = now;
            }
            var timerStr = FormatOnAirTimer(_onAirElapsed);
            if (!Equals(TimerBtn.Content, timerStr)) TimerBtn.Content = timerStr;
            _fullscreenHud?.UpdateClockAndTimer(clockStr, timerStr, _onAirTimerRunning);
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _toastTimer.Tick += (_, _) =>
        {
            ToastText.Text = "";
            _toastTimer.Stop();
        };

        Loaded += MainWindow_Loaded;
        LocationChanged += (_, _) => _fullscreenHud?.RepositionOverOwner();
        SizeChanged += (_, _) => _fullscreenHud?.RepositionOverOwner();
        StateChanged += (_, _) => UpdateFullscreenHudVisibility();
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
    }

    private static string FormatOnAirTimer(TimeSpan elapsed) =>
        $"⏱ {(int)elapsed.TotalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        BindPresetDropdown();
        BindAllSlotsToCurrentPreset();
        RebuildGridLayout();
        UpdateToolbarVisuals();

        // Only primary window registers system-wide hotkeys and HTTP control server
        if (!_isSecondary)
        {
            _hotkeyService.SlotAudioTriggered += idx => Dispatcher.Invoke(() => OnSlotAudioToggle(idx, false));
            _hotkeyService.MuteAllTriggered += () => Dispatcher.Invoke(MuteAll);
            _hotkeyService.Attach(this, _settings.EnableGlobalHotkeys);
            ConfigureHttpApi();
        }
        UpdateStatusBar();
        ApplyLanguage();
        ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
        _perfTimer.Start();
        _clockTimer.Start();

        if (!_isSecondary)
            _ = CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        var (hasUpdate, tag, url) = await UpdateCheckerService.CheckAsync();
        if (hasUpdate && UpdateCheckerService.IsTrustedReleaseUrl(url))
        {
            _updateReleaseUrl = url;
            if (!Dispatcher.HasShutdownStarted && IsLoaded)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!IsLoaded) return;
                    UpdateLinkBtn.Content = L10n.T($"⬆ 새 버전 {tag}", $"⬆ Update {tag}");
                    UpdateLinkBtn.Visibility = Visibility.Visible;
                });
            }
        }
    }

    private void UpdateLinkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!UpdateCheckerService.IsTrustedReleaseUrl(_updateReleaseUrl)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _updateReleaseUrl,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void ToggleOnAirTimer()
    {
        _onAirTimerRunning = !_onAirTimerRunning;
        _onAirLastTickUtc = DateTime.UtcNow;
        TimerBtn.Style = (Style)FindResource(_onAirTimerRunning ? "MvAccentButtonStyle" : "MvButtonStyle");
        _fullscreenHud?.UpdateClockAndTimer(DateTime.Now.ToString("HH:mm:ss"), FormatOnAirTimer(_onAirElapsed), _onAirTimerRunning);
    }

    private void ResetOnAirTimer()
    {
        _onAirTimerRunning = false;
        _onAirElapsed = TimeSpan.Zero;
        TimerBtn.Content = "⏱ 00:00:00";
        TimerBtn.Style = (Style)FindResource("MvButtonStyle");
        _fullscreenHud?.UpdateClockAndTimer(DateTime.Now.ToString("HH:mm:ss"), "⏱ 00:00:00", false);
    }

    private void TimerBtn_Click(object sender, RoutedEventArgs e) => ToggleOnAirTimer();

    private void TimerBtn_RightClick(object sender, MouseButtonEventArgs e)
    {
        ResetOnAirTimer();
        e.Handled = true;
    }

    private void UpdateFullscreenHudVisibility()
    {
        bool shouldShow = _isFullscreen && _settings.ShowClock && !_settings.CleanView && WindowState != WindowState.Minimized && IsLoaded;
        if (shouldShow)
        {
            if (_fullscreenHud == null)
            {
                _fullscreenHud = new FullscreenHudWindow(this);
                _fullscreenHud.TimerToggleRequested += ToggleOnAirTimer;
                _fullscreenHud.TimerResetRequested += ResetOnAirTimer;
            }
            _fullscreenHud.UpdateClockAndTimer(DateTime.Now.ToString("HH:mm:ss"), FormatOnAirTimer(_onAirElapsed), _onAirTimerRunning);
            _fullscreenHud.UpdateAudioTally(AudioStatusText.Text, _activeAudioSlots.Count > 0);
            if (!_fullscreenHud.IsVisible) _fullscreenHud.Show();
            _fullscreenHud.RepositionOverOwner();
        }
        else
        {
            if (_fullscreenHud != null && _fullscreenHud.IsVisible)
                _fullscreenHud.Hide();
        }
    }

    private void ApplyLanguage()
    {
        L10n.Lang = _settings.Language;
        BtnSavePreset.Content = L10n.T("저장", "Save");
        BtnManagePresets.Content = L10n.T("관리", "Presets");
        BtnMuteAll.Content = L10n.T("음소거", "Mute");
        BtnStats.Content = L10n.T("통계", "Stats");
        BtnClean.Content = L10n.T("클린", "Clean");
        BtnFullscreen.Content = L10n.T("⛶ 전체", "⛶ Full");
        BtnSyncAll.Content = L10n.T("동기화", "Sync");
        BtnSleepAll.Content = _allSleeping ? L10n.T("▶ 복귀", "▶ Wake") : L10n.T("⏸ 절전", "⏸ Sleep");
        BtnNewWin.Content = L10n.T("+ 창", "+ Win");
        BtnPin.Content = "📌";
        BtnSettings.Content = L10n.T("⚙ 설정", "⚙ Set");
        LblStatusAudio.Text = L10n.T("출력: ", "Audio: ");
        LblStatusHotkey.Text = L10n.T("전역 단축키: ", "Hotkeys: ");
        ClockPanel.Visibility = _settings.ShowClock ? Visibility.Visible : Visibility.Collapsed;
        UpdateToolbarVisuals();
        UpdateStatusBar();
    }

    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_isSecondary && _settings.ClearWebSessionOnExit && !_sessionClearedForClose)
        {
            e.Cancel = true;
            _sessionClearedForClose = true;
            try { await Engines.WebView2SharedEnvironment.ClearAllWebSessionDataAsync(); } catch { }
            Close();
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _perfTimer.Stop();
        _clockTimer.Stop();
        _toastTimer.Stop();
        try { _fullscreenHud?.Close(); } catch { }
        _fullscreenHud = null;
        if (!_isSecondary)
        {
            foreach (var sec in _secondaryWindows.ToArray())
            {
                try { sec.Close(); } catch { }
            }
            _secondaryWindows.Clear();
        }
        _hotkeyService.Dispose();
        _httpServer.Dispose();
        _sysMonitor.Dispose();
        if (!_isSecondary) SaveState();
        foreach (var ctrl in _slotControls) ctrl.Dispose();
    }

    private void ConfigureHttpApi()
    {
        _httpServer.OnGetStatus = () => Dispatcher.Invoke(() => new
        {
            preset = _currentPreset.Name,
            layout = _layout.ToString(),
            activeAudioChannels = _activeAudioSlots.OrderBy(i => i).Select(i => i + 1).ToArray(),
            slots = _currentPreset.Slots.Select(s => new { ch = s.Index + 1, s.Name, kind = s.Kind.ToString(), url = SecretProtector.SanitizeUrlForLogs(s.Url) }).ToArray()
        });
        _httpServer.OnSelectAudio = (idx, multi) => Dispatcher.Invoke(() => OnSlotAudioToggle(idx, multi));
        _httpServer.OnMuteAll = () => Dispatcher.Invoke(MuteAll);
        _httpServer.OnSetLayout = mode => Dispatcher.Invoke(() => SetLayout(mode));
        _httpServer.OnSyncAll = () => Dispatcher.Invoke(SyncAll);
        _httpServer.OnLoadPreset = name => Dispatcher.Invoke(() =>
        {
            var found = _presets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (found == null) return false;
            SelectPreset(found);
            return true;
        });

        if (_settings.EnableHttpApi)
        {
            if (!_httpServer.Start(_settings.HttpApiPort, _settings.HttpApiKey))
                ShowToast(L10n.T($"⚠ HTTP API 포트 {_settings.HttpApiPort} 바인딩 실패", $"⚠ Failed to bind HTTP API port {_settings.HttpApiPort}"));
        }
        else _httpServer.Stop();
    }

    private void BindPresetDropdown()
    {
        _suppressPresetChange = true;
        PresetCombo.ItemsSource = null;
        PresetCombo.ItemsSource = _presets;
        PresetCombo.SelectedItem = _currentPreset;
        _suppressPresetChange = false;
    }

    private bool IsHighMultiChannel => _maximizedSlotIndex == null && GetVisibleSlotCount(_layout) >= 5;

    private void BindAllSlotsToCurrentPreset()
    {
        _currentPreset.EnsureNineSlots();
        bool highMulti = IsHighMultiChannel;
        for (int i = 0; i < 9; i++)
        {
            _slotControls[i].Bind(i, _currentPreset.Slots[i], _settings, _activeAudioSlots.Contains(i), _maximizedSlotIndex == i, highMulti);
        }
    }

    private static LayoutMode NormalizeLayout(LayoutMode mode) => mode switch
    {
        LayoutMode.Grid2x2 => LayoutMode.Grid2x2,
        LayoutMode.Grid3x3 => LayoutMode.Grid3x3,
        LayoutMode.Top2Bottom5 or LayoutMode.Top2Bottom4 or LayoutMode.Main1Plus5 or LayoutMode.Main1Plus7 => LayoutMode.Top2Bottom5,
        _ => LayoutMode.Grid2x2
    };

    private static int GetVisibleSlotCount(LayoutMode mode) => NormalizeLayout(mode) switch
    {
        LayoutMode.Grid2x2 => 4,
        LayoutMode.Grid3x3 => 9,
        LayoutMode.Top2Bottom5 => 7,
        _ => 9
    };

    private void RebuildGridLayout()
    {
        MultiviewGrid.Children.Clear();
        MultiviewGrid.RowDefinitions.Clear();
        MultiviewGrid.ColumnDefinitions.Clear();

        // Collapse all slots first so hidden HwndHost (libmpv) windows never bleed over visible/maximized slots
        for (int i = 0; i < 9; i++)
            _slotControls[i].Visibility = Visibility.Collapsed;

        if (_maximizedSlotIndex is int maxIdx)
        {
            MultiviewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            MultiviewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var ctrl = _slotControls[maxIdx];
            ctrl.Visibility = Visibility.Visible;
            Grid.SetRow(ctrl, 0);
            Grid.SetColumn(ctrl, 0);
            Grid.SetRowSpan(ctrl, 1);
            Grid.SetColumnSpan(ctrl, 1);
            MultiviewGrid.Children.Add(ctrl);
            ctrl.UpdateViewFlags(_settings, _activeAudioSlots.Contains(maxIdx), true, false);
            UpdateToolbarVisuals();
            return;
        }

        _layout = NormalizeLayout(_layout);

        switch (_layout)
        {
            case LayoutMode.Grid2x2:
                AddGridTracks(2, 2);
                for (int i = 0; i < 4; i++) PlaceSlot(i, i / 2, i % 2);
                break;

            case LayoutMode.Grid3x3:
                AddGridTracks(3, 3);
                for (int i = 0; i < 9; i++) PlaceSlot(i, i / 3, i % 3);
                break;

            case LayoutMode.Top2Bottom5:
                // Top row (5* height): 2 large slots; Bottom row (2* height): 5 small ~16:9 slots (10-column LCM grid)
                MultiviewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Star) });
                MultiviewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
                for (int c = 0; c < 10; c++)
                    MultiviewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                PlaceSlot(0, 0, 0, rowSpan: 1, colSpan: 5);
                PlaceSlot(1, 0, 5, rowSpan: 1, colSpan: 5);
                PlaceSlot(2, 1, 0, rowSpan: 1, colSpan: 2);
                PlaceSlot(3, 1, 2, rowSpan: 1, colSpan: 2);
                PlaceSlot(4, 1, 4, rowSpan: 1, colSpan: 2);
                PlaceSlot(5, 1, 6, rowSpan: 1, colSpan: 2);
                PlaceSlot(6, 1, 8, rowSpan: 1, colSpan: 2);
                break;
        }

        UpdateToolbarVisuals();
    }

    private void AddGridTracks(int rows, int cols)
    {
        for (int r = 0; r < rows; r++)
            MultiviewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        for (int c = 0; c < cols; c++)
            MultiviewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
    }

    private void PlaceSlot(int index, int row, int col, int rowSpan = 1, int colSpan = 1)
    {
        var ctrl = _slotControls[index];
        ctrl.Visibility = Visibility.Visible;
        Grid.SetRow(ctrl, row);
        Grid.SetColumn(ctrl, col);
        Grid.SetRowSpan(ctrl, rowSpan);
        Grid.SetColumnSpan(ctrl, colSpan);
        MultiviewGrid.Children.Add(ctrl);
        ctrl.UpdateViewFlags(_settings, _activeAudioSlots.Contains(index), false, IsHighMultiChannel);
    }

    private void UpdateToolbarVisuals()
    {
        Style normal = (Style)FindResource("MvButtonStyle");
        Style active = (Style)FindResource("MvAccentButtonStyle");

        BtnLayout2x2.Style = (_maximizedSlotIndex == null && _layout == LayoutMode.Grid2x2) ? active : normal;
        BtnLayout3x3.Style = (_maximizedSlotIndex == null && _layout == LayoutMode.Grid3x3) ? active : normal;
        BtnLayout2p5.Style = (_maximizedSlotIndex == null && _layout == LayoutMode.Top2Bottom5) ? active : normal;

        BtnStats.Style = _settings.ShowStatsOverlay ? active : normal;
        BtnClean.Style = _settings.CleanView ? active : normal;
        BtnHoverLock.Style = _settings.HoverLock ? active : normal;
        BtnHoverLock.Content = _settings.HoverLock ? L10n.T("🔒 잠금 ON", "🔒 Lock ON") : L10n.T("🔓 잠금 OFF", "🔓 Lock OFF");
        BtnFullscreen.Style = _isFullscreen ? active : normal;
        BtnSleepAll.Style = _allSleeping ? active : normal;
        BtnSleepAll.Content = _allSleeping ? L10n.T("▶ 복귀", "▶ Wake") : L10n.T("⏸ 절전", "⏸ Sleep");
        BtnPin.Style = _settings.AlwaysOnTop ? active : normal;
        ClockPanel.Visibility = _settings.ShowClock ? Visibility.Visible : Visibility.Collapsed;
        BtnTheme.Content = _settings.IsDarkTheme ? "☀️" : "🌙";

        UpdateAudioPill();
        UpdateFullscreenHudVisibility();
    }

    private void UpdateAudioPill()
    {
        if (_activeAudioSlots.Count == 0)
        {
            AudioStatusText.Text = L10n.T("🔇 전체 음소거", "🔇 All Muted");
            AudioStatusPill.SetResourceReference(Border.BackgroundProperty, "ButtonBgBrush");
            AudioStatusPill.SetResourceReference(Border.BorderBrushProperty, "BorderBrushTheme");
        }
        else if (_activeAudioSlots.Count == 1)
        {
            int idx = _activeAudioSlots.First();
            AudioStatusText.Text = $"🔊 CH {idx + 1}: {_currentPreset.Slots[idx].Name}";
            AudioStatusPill.SetResourceReference(Border.BackgroundProperty, "AudioActiveSoftBrush");
            AudioStatusPill.SetResourceReference(Border.BorderBrushProperty, "AudioActiveBrush");
        }
        else
        {
            var nums = string.Join(", ", _activeAudioSlots.OrderBy(i => i).Select(i => i + 1));
            AudioStatusText.Text = L10n.T($"🔊 멀티 청취: CH {nums}", $"🔊 Multi: CH {nums}");
            AudioStatusPill.SetResourceReference(Border.BackgroundProperty, "AudioActiveSoftBrush");
            AudioStatusPill.SetResourceReference(Border.BorderBrushProperty, "AudioActiveBrush");
        }
        _fullscreenHud?.UpdateAudioTally(AudioStatusText.Text, _activeAudioSlots.Count > 0);
    }

    private void UpdateStatusBar()
    {
        StatusAudioDevice.Text = string.IsNullOrWhiteSpace(_settings.AudioOutputDeviceId)
            ? L10n.T("시스템 기본 출력 장치", "System Default Output")
            : _settings.AudioOutputDeviceName;
        StatusHotkey.Text = !_settings.EnableGlobalHotkeys
            ? "OFF"
            : (_hotkeyService.HasConflict
                ? L10n.T($"일부 충돌 ({_hotkeyService.RegisteredCount}/10)", $"Conflict ({_hotkeyService.RegisteredCount}/10)")
                : "ON (Alt+1~9)");
        StatusApi.Text = _httpServer.IsRunning
            ? L10n.T($"HTTP :{_httpServer.Port} 활성", $"HTTP :{_httpServer.Port} Active")
            : (_settings.EnableHttpApi && !_isSecondary ? L10n.T("포트 충돌", "Port Error") : "OFF");
    }

    private void ShowToast(string msg)
    {
        ToastText.Text = $"• {msg}";
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void SaveState()
    {
        _settings.LastLayout = _layout;
        _settings.LastPresetName = _currentPreset.Name;
        _currentPreset.Layout = _layout;
        PresetService.SaveSettings(_settings);
        PresetService.SavePresets(_presets);
    }

    // ================= SLOT CALLBACKS =================
    private void HandleSlotNumberKey(int slotIndex, bool multi)
    {
        if (slotIndex < 0 || slotIndex >= 9) return;
        if (!multi && _maximizedSlotIndex != null)
        {
            // When zoomed into a single slot via Tab, 1~9 switches the maximized video source
            // with smart audio follow (muted stays muted; active audio follows the switched channel; same key toggles audio)
            if (_maximizedSlotIndex == slotIndex)
            {
                OnSlotAudioToggle(slotIndex, false);
                return;
            }
            _maximizedSlotIndex = slotIndex;
            _targetedSlotIndex = slotIndex;
            bool audioFollowed = false;
            if (_activeAudioSlots.Count > 0)
            {
                _activeAudioSlots.Clear();
                _activeAudioSlots.Add(slotIndex);
                audioFollowed = true;
            }
            RebuildGridLayout();
            for (int i = 0; i < 9; i++)
                _slotControls[i].UpdateViewFlags(_settings, _activeAudioSlots.Contains(i), _maximizedSlotIndex == i, IsHighMultiChannel);
            UpdateAudioPill();
            ShowToast(audioFollowed
                ? $"CH {slotIndex + 1} ({_currentPreset.Slots[slotIndex].Name}) 확대 + 오디오 전환"
                : $"CH {slotIndex + 1} ({_currentPreset.Slots[slotIndex].Name}) 확대 전환 (음소거 유지)");
            return;
        }
        OnSlotAudioToggle(slotIndex, multi);
    }

    private void OnSlotAudioToggle(int slotIndex, bool multi)
    {
        if (slotIndex < 0 || slotIndex >= 9) return;
        int visible = GetVisibleSlotCount(_layout);
        if (_maximizedSlotIndex == null && slotIndex >= visible) return;
        _targetedSlotIndex = slotIndex;

        if (multi)
        {
            if (!_activeAudioSlots.Add(slotIndex))
                _activeAudioSlots.Remove(slotIndex);
        }
        else
        {
            if (_activeAudioSlots.Count == 1 && _activeAudioSlots.Contains(slotIndex))
            {
                _activeAudioSlots.Clear();
                ShowToast("전체 음소거");
            }
            else
            {
                _activeAudioSlots.Clear();
                _activeAudioSlots.Add(slotIndex);
                ShowToast($"CH {slotIndex + 1} ({_currentPreset.Slots[slotIndex].Name}) 오디오 솔로 출력");
            }
        }

        bool highMulti = IsHighMultiChannel;
        for (int i = 0; i < 9; i++)
            _slotControls[i].UpdateViewFlags(_settings, _activeAudioSlots.Contains(i), _maximizedSlotIndex == i, highMulti);

        UpdateAudioPill();
    }

    private void OnSlotConfigRequested(int slotIndex)
    {
        var dlg = new SourcePickerWindow(slotIndex, _currentPreset.Slots[slotIndex], _settings) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _currentPreset.Slots[slotIndex] = dlg.ResultConfig;
            _currentPreset.Slots[slotIndex].Index = slotIndex;
            _slotControls[slotIndex].Bind(slotIndex, _currentPreset.Slots[slotIndex], _settings, _activeAudioSlots.Contains(slotIndex), _maximizedSlotIndex == slotIndex, IsHighMultiChannel);
            UpdateAudioPill();
            SaveState();
            ShowToast($"CH {slotIndex + 1} 소스 설정 적용 완료");
        }
    }

    private void OnSlotMaximizeToggle(int slotIndex)
    {
        _targetedSlotIndex = slotIndex;
        _maximizedSlotIndex = _maximizedSlotIndex == slotIndex ? null : slotIndex;
        RebuildGridLayout();
    }

    private void ToggleTabMaximize(int preferredSlot)
    {
        if (_maximizedSlotIndex != null)
        {
            _maximizedSlotIndex = null;
            RebuildGridLayout();
            ShowToast("멀티뷰 그리드로 복귀");
            return;
        }
        int visible = GetVisibleSlotCount(_layout);
        int target = preferredSlot >= 0 && preferredSlot < visible ? preferredSlot : 0;
        _targetedSlotIndex = target;
        _maximizedSlotIndex = target;
        RebuildGridLayout();
        ShowToast($"CH {target + 1} ({_currentPreset.Slots[target].Name}) 전체 확대 (Tab/ESC 복귀)");
    }

    private void OnSlotSwapRequested(int fromIdx, int toIdx)
    {
        (_currentPreset.Slots[fromIdx], _currentPreset.Slots[toIdx]) = (_currentPreset.Slots[toIdx], _currentPreset.Slots[fromIdx]);
        _currentPreset.Slots[fromIdx].Index = fromIdx;
        _currentPreset.Slots[toIdx].Index = toIdx;

        bool fromAudio = _activeAudioSlots.Contains(fromIdx);
        bool toAudio = _activeAudioSlots.Contains(toIdx);
        _activeAudioSlots.Remove(fromIdx);
        _activeAudioSlots.Remove(toIdx);
        if (fromAudio) _activeAudioSlots.Add(toIdx);
        if (toAudio) _activeAudioSlots.Add(fromIdx);

        bool highMulti = IsHighMultiChannel;
        _slotControls[fromIdx].Bind(fromIdx, _currentPreset.Slots[fromIdx], _settings, _activeAudioSlots.Contains(fromIdx), _maximizedSlotIndex == fromIdx, highMulti);
        _slotControls[toIdx].Bind(toIdx, _currentPreset.Slots[toIdx], _settings, _activeAudioSlots.Contains(toIdx), _maximizedSlotIndex == toIdx, highMulti);
        UpdateAudioPill();
        SaveState();
        ShowToast(L10n.T($"CH {fromIdx + 1} ↔ CH {toIdx + 1} 위치 스왑 완료", $"Swapped CH {fromIdx + 1} ↔ CH {toIdx + 1}"));
    }

    private void OnSlotSleepStateChanged(int slotIndex, bool sleeping)
    {
        if (sleeping && _activeAudioSlots.Remove(slotIndex))
            UpdateAudioPill();
        if (!sleeping && _allSleeping)
        {
            _allSleeping = false;
            UpdateToolbarVisuals();
        }
    }

    private void OnSlotCleared(int slotIndex)
    {
        if (_activeAudioSlots.Remove(slotIndex))
            UpdateAudioPill();
    }

    private void OnSlotNameChanged(int slotIndex, string newName)
    {
        _currentPreset.Slots[slotIndex].Name = newName;
        UpdateAudioPill();
        SaveState();
        ShowToast($"CH {slotIndex + 1} 이름 변경: {newName}");
    }

    private void OnSlotUrlEdited(int slotIndex, string newUrl)
    {
        SaveState();
        ShowToast($"CH {slotIndex + 1} 주소 변경 적용");
    }

    private void OnLocalFileDropped(int slotIndex, string filePath)
    {
        var slot = _currentPreset.Slots[slotIndex];
        slot.Kind = SourceKind.Local;
        slot.PlatformLabel = "LOCAL";
        slot.Url = filePath;
        slot.LocalWatchFolder = Path.GetDirectoryName(filePath) ?? slot.LocalWatchFolder;
        if (slot.Name.StartsWith("CH ") || slot.Name == "빈 슬롯")
            slot.Name = Path.GetFileNameWithoutExtension(filePath);

        _slotControls[slotIndex].Bind(slotIndex, slot, _settings, _activeAudioSlots.Contains(slotIndex), _maximizedSlotIndex == slotIndex, IsHighMultiChannel);
        SaveState();
        ShowToast(L10n.T($"CH {slotIndex + 1} 로컬 영상 로드: {Path.GetFileName(filePath)}", $"CH {slotIndex + 1} loaded: {Path.GetFileName(filePath)}"));
    }

    // ================= TOOLBAR & KEYBOARD =================
    private void SetLayout(LayoutMode mode)
    {
        _layout = NormalizeLayout(mode);
        _maximizedSlotIndex = null;
        int visible = GetVisibleSlotCount(_layout);
        if (_activeAudioSlots.RemoveWhere(i => i >= visible) > 0)
        {
            bool highMulti = IsHighMultiChannel;
            for (int i = visible; i < 9; i++)
                _slotControls[i].UpdateViewFlags(_settings, false, false, highMulti);
        }
        RebuildGridLayout();
        SaveState();
    }

    private void SelectPreset(PresetProfile preset)
    {
        _currentPreset = preset;
        _currentPreset.EnsureNineSlots();
        _layout = NormalizeLayout(_currentPreset.Layout);
        _maximizedSlotIndex = null;
        _allSleeping = false;
        int visible = GetVisibleSlotCount(_layout);
        _activeAudioSlots.RemoveWhere(i => i >= visible);
        BindPresetDropdown();
        BindAllSlotsToCurrentPreset();
        RebuildGridLayout();
        UpdateAudioPill();
        ShowToast(L10n.T($"프리셋 불러오기: {_currentPreset.Name}", $"Loaded preset: {_currentPreset.Name}"));
    }

    private void MuteAll()
    {
        _activeAudioSlots.Clear();
        bool highMulti = IsHighMultiChannel;
        for (int i = 0; i < 9; i++)
            _slotControls[i].UpdateViewFlags(_settings, false, _maximizedSlotIndex == i, highMulti);
        UpdateAudioPill();
        ShowToast(L10n.T("전체 음소거", "All Muted"));
    }

    private void SyncAll()
    {
        int visible = GetVisibleSlotCount(_layout);
        for (int i = 0; i < visible; i++)
            _slotControls[i].SyncToLiveOrReload();
        ShowToast("모든 라이브 스트림 동기화/새로고침 실행");
    }

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPresetChange) return;
        if (PresetCombo.SelectedItem is PresetProfile p) SelectPreset(p);
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        SaveState();
        ShowToast($"프리셋 '{_currentPreset.Name}' 저장 완료");
    }

    private void ManagePresets_Click(object sender, RoutedEventArgs e)
    {
        var previousPreset = _currentPreset;
        var dlg = new PresetManagerWindow(_presets, _currentPreset) { Owner = this };
        dlg.ShowDialog();
        PresetProfile target = _currentPreset;
        if (!_presets.Contains(target))
            target = _presets.First();
        if (dlg.SelectedPreset != null && _presets.Contains(dlg.SelectedPreset))
            target = dlg.SelectedPreset;

        if (!ReferenceEquals(target, previousPreset))
        {
            SelectPreset(target);
        }
        else
        {
            // Active preset unchanged: refresh dropdown names without disrupting running live streams
            BindPresetDropdown();
        }
        SaveState();
    }

    private void NewWindow_Click(object sender, RoutedEventArgs e)
    {
        var win = new MainWindow(isSecondary: true);
        _secondaryWindows.Add(win);
        win.Closed += (_, _) => _secondaryWindows.Remove(win);
        win.Show();
        ShowToast(L10n.T("보조 모니터용 새 멀티뷰 창을 열었습니다", "Opened secondary multiview window"));
    }

    private void Snapshot_Click(object sender, RoutedEventArgs e) => CaptureGridSnapshot();

    private void CaptureGridSnapshot()
    {
        string tag = _maximizedSlotIndex is int m
            ? $"CH{m + 1}_{_currentPreset.Slots[m].Name}"
            : $"{_layout}";
        var path = SnapshotService.CaptureElementToPng(MultiviewGrid, tag);
        if (!string.IsNullOrEmpty(path))
            ShowToast(L10n.T($"📷 스냅샷 저장됨: {Path.GetFileName(path)}", $"📷 Snapshot saved: {Path.GetFileName(path)}"));
        else
            ShowToast(L10n.T("⚠ 스냅샷 캡처 실패", "⚠ Snapshot capture failed"));
    }

    private void LayoutBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<LayoutMode>(tag, out var mode))
            SetLayout(mode);
    }

    private void MuteAll_Click(object sender, RoutedEventArgs e) => MuteAll();

    private void ToggleStats_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowStatsOverlay = !_settings.ShowStatsOverlay;
        RefreshAllSlotFlags();
        SaveState();
    }

    private void ToggleClean_Click(object sender, RoutedEventArgs e)
    {
        _settings.CleanView = !_settings.CleanView;
        RefreshAllSlotFlags();
        SaveState();
        ShowToast(_settings.CleanView ? "클린뷰 ON (H 키로 복귀)" : "클린뷰 OFF");
    }

    private void ToggleHoverLock_Click(object sender, RoutedEventArgs e)
    {
        _settings.HoverLock = !_settings.HoverLock;
        RefreshAllSlotFlags();
        SaveState();
        ShowToast(_settings.HoverLock ? "🔒 마우스 오버 잠금 ON (F10으로 해제)" : "🔓 마우스 오버 잠금 OFF");
    }

    private void ToggleFullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        if (_isFullscreen)
        {
            _prevWindowState = WindowState;
            TopToolbar.Visibility = Visibility.Collapsed;
            BottomStatusBar.Visibility = Visibility.Collapsed;
            MultiviewGrid.Margin = new Thickness(0);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            TopToolbar.Visibility = Visibility.Visible;
            BottomStatusBar.Visibility = Visibility.Visible;
            MultiviewGrid.Margin = new Thickness(6);
            ResizeMode = ResizeMode.CanResize;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _prevWindowState;
            ShowToast("전체화면 모드 해제");
        }
        UpdateToolbarVisuals();
    }

    private void SyncAll_Click(object sender, RoutedEventArgs e) => SyncAll();

    private void ToggleSleepAll_Click(object sender, RoutedEventArgs e)
    {
        _allSleeping = !_allSleeping;
        if (_allSleeping) _activeAudioSlots.Clear();
        RefreshAllSlotFlags();
        for (int i = 0; i < 9; i++)
            _slotControls[i].SetSleeping(_allSleeping);
        UpdateToolbarVisuals();
        UpdateAudioPill();
        ShowToast(_allSleeping
            ? L10n.T("⏸ 모든 슬롯 일괄 절전 모드 (리소스·트래픽 절약)", "⏸ All slots sleeping")
            : L10n.T("▶ 모든 슬롯 복귀 완료", "▶ All slots resumed"));
    }

    private void TogglePin_Click(object sender, RoutedEventArgs e)
    {
        _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
        Topmost = _settings.AlwaysOnTop;
        UpdateToolbarVisuals();
        SaveState();
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings.IsDarkTheme = !_settings.IsDarkTheme;
        App.ApplyTheme(_settings.IsDarkTheme);
        RefreshAllSlotFlags();
        SaveState();
        ShowToast(_settings.IsDarkTheme ? "Dark 모드 적용" : "Light 모드 적용");
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(_settings) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            bool omtPrefChanged = _settings.PreferOmtPreviewStream != dlg.Settings.PreferOmtPreviewStream;
            bool ndiPrefChanged = _settings.PreferNdiLowBandwidth != dlg.Settings.PreferNdiLowBandwidth;
            _settings = dlg.Settings;
            _hotkeyService.SetEnabled(_settings.EnableGlobalHotkeys);
            ConfigureHttpApi();
            ApplyLanguage();
            if (omtPrefChanged || ndiPrefChanged)
            {
                for (int i = 0; i < 9; i++)
                {
                    if (omtPrefChanged && _currentPreset.Slots[i].Kind == SourceKind.Omt)
                        _currentPreset.Slots[i].OmtPreviewQuality = _settings.PreferOmtPreviewStream;
                    if (ndiPrefChanged && _currentPreset.Slots[i].Kind == SourceKind.Ndi)
                        _currentPreset.Slots[i].NdiLowBandwidth = _settings.PreferNdiLowBandwidth;
                }
            }
            RefreshAllSlotFlags();
            if (omtPrefChanged || ndiPrefChanged)
            {
                for (int i = 0; i < 9; i++)
                    _slotControls[i].ReloadOmtOrNdiIfActive();
            }
            UpdateStatusBar();
            SaveState();
            ShowToast(L10n.T("환경 설정이 적용되었습니다", "Settings applied"));
        }
    }

    private void RefreshAllSlotFlags()
    {
        bool highMulti = IsHighMultiChannel;
        for (int i = 0; i < 9; i++)
            _slotControls[i].UpdateViewFlags(_settings, _activeAudioSlots.Contains(i), _maximizedSlotIndex == i, highMulti);
        UpdateToolbarVisuals();
    }

    private void OnWebShortcutReceived(int sourceSlotIndex, string action, int index)
    {
        _targetedSlotIndex = sourceSlotIndex;
        switch (action)
        {
            case "solo" when index >= 0:
                HandleSlotNumberKey(index, false);
                break;
            case "multi" when index >= 0:
                HandleSlotNumberKey(index, true);
                break;
            case "mute":
                MuteAll();
                break;
            case "clean":
                ToggleClean_Click(this, new RoutedEventArgs());
                break;
            case "stats":
                ToggleStats_Click(this, new RoutedEventArgs());
                break;
            case "hover_lock":
                ToggleHoverLock_Click(this, new RoutedEventArgs());
                break;
            case "tab_maximize":
                ToggleTabMaximize(sourceSlotIndex);
                break;
            case "fullscreen":
                ToggleFullscreen();
                break;
            case "snapshot":
                CaptureGridSnapshot();
                break;
            case "escape":
                if (_maximizedSlotIndex != null)
                {
                    _maximizedSlotIndex = null;
                    RebuildGridLayout();
                }
                else if (_isFullscreen)
                {
                    ToggleFullscreen();
                }
                break;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Ignore shortcuts while typing in any TextBox or interacting with a focused ComboBox
        if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem || _slotControls.Any(c => c.IsEditingName))
            return;

        // Handle WPF Key.System so F10 never activates the system menu bar
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None)
        {
            ToggleTabMaximize(_targetedSlotIndex);
            e.Handled = true;
            return;
        }
        if (key == Key.Escape)
        {
            if (_maximizedSlotIndex != null)
            {
                _maximizedSlotIndex = null;
                RebuildGridLayout();
                e.Handled = true;
                return;
            }
            if (_isFullscreen)
            {
                ToggleFullscreen();
                e.Handled = true;
                return;
            }
        }
        if (key == Key.F9)
        {
            ToggleStats_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (key == Key.F10)
        {
            ToggleHoverLock_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (key == Key.F12)
        {
            CaptureGridSnapshot();
            e.Handled = true;
            return;
        }
        if (key == Key.H)
        {
            ToggleClean_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (key == Key.M)
        {
            MuteAll();
            e.Handled = true;
            return;
        }

        // Number keys 1..9 & Numpad 1..9 -> Audio Solo / Shift+Multi
        int slotIdx = key switch
        {
            >= Key.D1 and <= Key.D9 => (int)(key - Key.D1),
            >= Key.NumPad1 and <= Key.NumPad9 => (int)(key - Key.NumPad1),
            _ => -1
        };

        if (slotIdx >= 0)
        {
            bool multi = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            HandleSlotNumberKey(slotIdx, multi);
            e.Handled = true;
        }
    }
}
