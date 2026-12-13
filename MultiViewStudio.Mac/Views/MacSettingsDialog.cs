using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MultiViewStudio.Mac.Models;
using MultiViewStudio.Mac.Services;

namespace MultiViewStudio.Mac.Views;

public sealed class MacSettingsDialog : Window
{
    public AppSettings ResultSettings { get; }
    public PresetProfile? ImportedPreset { get; private set; }

    private readonly ComboBox _langCombo;
    private readonly CheckBox _showClockCheck;
    private readonly CheckBox _showVuCheck;
    private readonly CheckBox _omtPreviewCheck;
    private readonly TextBox _reconnectBox;
    private readonly CheckBox _httpApiCheck;
    private readonly TextBox _httpPortBox;

    public MacSettingsDialog(AppSettings current, PresetProfile currentPreset)
    {
        ResultSettings = new AppSettings
        {
            Language = current.Language,
            IsDarkTheme = current.IsDarkTheme,
            LastLayout = current.LastLayout,
            LastPresetName = current.LastPresetName,
            ShowStatsOverlay = current.ShowStatsOverlay,
            CleanView = current.CleanView,
            HoverLock = current.HoverLock,
            ShowClock = current.ShowClock,
            AlwaysOnTop = current.AlwaysOnTop,
            ShowVuMeters = current.ShowVuMeters,
            PreferOmtPreviewStream = current.PreferOmtPreviewStream,
            AutoReconnectSeconds = current.AutoReconnectSeconds,
            EnableHttpApi = current.EnableHttpApi,
            HttpApiPort = current.HttpApiPort,
            HttpApiKey = current.HttpApiKey
        };

        bool isEn = string.Equals(current.Language, "en", StringComparison.OrdinalIgnoreCase);
        Title = isEn ? "Settings — MultiView Studio (macOS)" : "환경 설정 — MultiView Studio (macOS)";
        Width = 560;
        Height = 470;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _langCombo = new ComboBox { Width = 180 };
        _langCombo.Items.Add("한국어 (Korean)");
        _langCombo.Items.Add("English");
        _langCombo.SelectedIndex = isEn ? 1 : 0;

        _showClockCheck = new CheckBox
        {
            Content = isEn ? "Show top digital clock & elapsed timer" : "상단 실시간 시계 · 방송 경과 타이머 표시",
            IsChecked = ResultSettings.ShowClock
        };
        _showVuCheck = new CheckBox
        {
            Content = isEn ? "Show stereo VU meters on slots" : "모든 슬롯 우측 스테레오 VU 미터 표시",
            IsChecked = ResultSettings.ShowVuMeters
        };
        _omtPreviewCheck = new CheckBox
        {
            Content = isEn ? "Prefer low-load OMT Preview stream" : "OMT 수신 시 저부하 Preview 스트림 우선 수신",
            IsChecked = ResultSettings.PreferOmtPreviewStream
        };

        _reconnectBox = new TextBox { Text = ResultSettings.AutoReconnectSeconds.ToString(), Width = 80 };
        _httpApiCheck = new CheckBox
        {
            Content = isEn ? "Enable Local HTTP Control API (localhost only)" : "로컬 HTTP 제어 API 활성화 (localhost 전용 · Stream Deck / Companion)",
            IsChecked = ResultSettings.EnableHttpApi
        };
        _httpPortBox = new TextBox { Text = ResultSettings.HttpApiPort.ToString(), Width = 90 };

        var exportBtn = new Button { Content = isEn ? "Export Preset JSON..." : "현재 프리셋 JSON 내보내기..." };
        exportBtn.Click += async (_, _) =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = isEn ? "Export Preset JSON" : "프리셋 JSON 내보내기",
                SuggestedFileName = $"{currentPreset.Name}.json",
                DefaultExtension = "json"
            });
            var path = file?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                var safe = new PresetProfile
                {
                    Name = currentPreset.Name,
                    Layout = currentPreset.Layout,
                    Slots = currentPreset.Slots.Select(s =>
                    {
                        var c = s.Clone();
                        c.SrtPassphrase = string.Empty;
                        return c;
                    }).ToList()
                };
                File.WriteAllText(path, JsonSerializer.Serialize(safe, MacPresetService.JsonOpts));
            }
        };

        var importBtn = new Button { Content = isEn ? "Import Preset JSON..." : "프리셋 JSON 불러오기..." };
        importBtn.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = isEn ? "Import Preset JSON" : "프리셋 JSON 불러오기",
                AllowMultiple = false
            });
            var path = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                try
                {
                    var p = JsonSerializer.Deserialize<PresetProfile>(File.ReadAllText(path), MacPresetService.JsonOpts);
                    if (p != null)
                    {
                        p.EnsureNineSlots();
                        ImportedPreset = p;
                        importBtn.Content = isEn ? $"Loaded: {p.Name}" : $"불러옴: {p.Name}";
                    }
                }
                catch { }
            }
        };

        var shortcutGuide = new TextBlock
        {
            Text = "1~9 : 오디오 솔로 (재입력 음소거)   |   Shift+1~9 : 멀티 청취\n" +
                   "Tab : 타겟 슬롯 확대 / 복귀        |   Fn+F9 / F10 / F11 : 통계 / 잠금 / 전체화면\n" +
                   "M : 전체 음소거                    |   H : 클린뷰   |   ESC : 확대·전체화면 복귀",
            FontFamily = new FontFamily("Menlo, Consolas, monospace"),
            FontSize = 11,
            Opacity = 0.8
        };

        var cancelBtn = new Button { Content = isEn ? "Cancel" : "취소" };
        cancelBtn.Click += (_, _) => Close(false);

        var saveBtn = new Button
        {
            Content = isEn ? "Save" : "저장",
            Background = Brush.Parse("#2563EB"),
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(16, 6)
        };
        saveBtn.Click += (_, _) =>
        {
            ResultSettings.Language = _langCombo.SelectedIndex == 1 ? "en" : "ko";
            ResultSettings.ShowClock = _showClockCheck.IsChecked == true;
            ResultSettings.ShowVuMeters = _showVuCheck.IsChecked == true;
            ResultSettings.PreferOmtPreviewStream = _omtPreviewCheck.IsChecked == true;
            ResultSettings.AutoReconnectSeconds = int.TryParse(_reconnectBox.Text, out int rc) ? Math.Max(0, rc) : 3;
            ResultSettings.EnableHttpApi = _httpApiCheck.IsChecked == true;
            ResultSettings.HttpApiPort = int.TryParse(_httpPortBox.Text, out int port) && port is > 1024 and < 65535 ? port : 8090;
            Close(true);
        };

        bool hasOmt = File.Exists(Path.Combine(AppContext.BaseDirectory, "libomt.dylib")) || File.Exists(Path.Combine(AppContext.BaseDirectory, "libvmx.dylib"));
        bool hasMpv = Engines.MacMpvHelper.FindMpvBinary() != null;
        var diagText = new TextBlock
        {
            Text = $"WKWebView ✓ · OMT {(hasOmt ? "✓" : "✗")} · mpv (SRT/RTMP) {(hasMpv ? "✓" : "✗")}",
            FontFamily = new FontFamily("Menlo, Consolas, monospace"),
            FontSize = 10.5,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center
        };

        var footerDock = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var actionBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancelBtn, saveBtn } };
        DockPanel.SetDock(actionBtns, Dock.Right);
        footerDock.Children.Add(actionBtns);
        footerDock.Children.Add(diagText);

        var body = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(16),
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = isEn ? "UI Language:" : "UI 언어:", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold },
                        _langCombo
                    }
                },
                _showClockCheck,
                _showVuCheck,
                _omtPreviewCheck,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = isEn ? "Auto-Reconnect (sec, 0=off):" : "자동 재연결 간격 (초, 0=끔):", VerticalAlignment = VerticalAlignment.Center },
                        _reconnectBox
                    }
                },
                _httpApiCheck,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "HTTP Port (127.0.0.1):", VerticalAlignment = VerticalAlignment.Center },
                        _httpPortBox
                    }
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { exportBtn, importBtn }
                },
                new Border
                {
                    BorderThickness = new Thickness(1),
                    BorderBrush = Brush.Parse("#334155"),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10),
                    Child = shortcutGuide
                },
                footerDock
            }
        };

        Content = new ScrollViewer { Content = body };
    }
}
