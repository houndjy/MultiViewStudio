using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MultiViewStudio.Mac.Models;
using MultiViewStudio.Mac.Services;

namespace MultiViewStudio.Mac.Views;

public sealed class MacSourceDialog : Window
{
    public SlotConfig ResultConfig { get; }
    private readonly TextBox _nameBox;
    private readonly Slider _gainSlider;
    private readonly TabControl _tabs;
    private readonly TextBox _webUrlBox;
    private readonly CheckBox _webCropCheck;
    private readonly ListBox _omtList;
    private readonly CheckBox _omtPreviewCheck;
    private readonly TextBox _privUrlBox;
    private readonly TextBox _srtLatencyBox;
    private readonly TextBox _srtStreamIdBox;
    private readonly TextBox _srtPassBox;
    private readonly RadioButton _rOmt;
    private readonly RadioButton _rSrt;
    private readonly RadioButton _rRtmp;
    private readonly RadioButton _rHls;
    private readonly TextBox _localFileBox;
    private readonly CheckBox _localLoopCheck;
    private string _webPlatform = "YouTube";

    public MacSourceDialog(int slotIndex, SlotConfig existing, AppSettings? settings = null)
    {
        ResultConfig = existing.Clone();
        _webPlatform = string.IsNullOrWhiteSpace(ResultConfig.PlatformLabel) || ResultConfig.Kind != SourceKind.Web
            ? "YouTube" : ResultConfig.PlatformLabel;
        bool isEn = string.Equals(settings?.Language, "en", StringComparison.OrdinalIgnoreCase);
        Title = isEn ? $"CH {slotIndex + 1} Source Settings" : $"CH {slotIndex + 1} 소스 설정";
        Width = 620;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _nameBox = new TextBox { Text = ResultConfig.Name, Watermark = isEn ? "Display Name" : "표시 이름" };
        _gainSlider = new Slider { Minimum = 0, Maximum = 200, Value = ResultConfig.VolumeGain };
        var gainLabel = new TextBlock { Text = $"{ResultConfig.VolumeGain}%", FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 12, FontWeight = FontWeight.SemiBold };
        _gainSlider.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) gainLabel.Text = $"{(int)_gainSlider.Value}%"; };

        // Web Tab
        _webUrlBox = new TextBox { Text = ResultConfig.Kind == SourceKind.Web ? ResultConfig.Url : "", Watermark = "https://..." };
        _webCropCheck = new CheckBox { Content = isEn ? "Web UI Crop (isolate video)" : "웹 UI 크롭(영상만 확대)", IsChecked = ResultConfig.WebCropEnabled };
        var pills = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (p, u) in new[]
        {
            ("YouTube", "https://www.youtube.com/live"),
            ("Twitch", "https://www.twitch.tv/"),
            ("SOOP", "https://play.sooplive.co.kr/"),
            ("Kick", "https://kick.com/"),
            ("X", "https://x.com/"),
            ("Facebook", "https://www.facebook.com/live/")
        })
        {
            var b = new Button { Content = p, Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) => { _webPlatform = p; _webUrlBox.Text = u; };
            pills.Children.Add(b);
        }
        var webPanel = new StackPanel { Spacing = 8, Margin = new Thickness(8), Children = { pills, _webUrlBox, _webCropCheck } };

        // Private Tab
        _rOmt = new RadioButton { Content = "OMT (LAN)", GroupName = "P", IsChecked = ResultConfig.Kind is SourceKind.Omt or SourceKind.Empty or SourceKind.Web or SourceKind.Local or SourceKind.Ndi };
        _rSrt = new RadioButton { Content = "SRT", GroupName = "P", IsChecked = ResultConfig.Kind == SourceKind.Srt };
        _rRtmp = new RadioButton { Content = "RTMP", GroupName = "P", IsChecked = ResultConfig.Kind == SourceKind.Rtmp };
        _rHls = new RadioButton { Content = "HLS (.m3u8)", GroupName = "P", IsChecked = ResultConfig.Kind == SourceKind.Hls };
        _omtList = new ListBox { Height = 85 };
        _omtPreviewCheck = new CheckBox
        {
            Content = "저부하 프리뷰 스트림 우선 수신 (해제 시 원본 고화질 HQ)",
            IsChecked = ResultConfig.Kind == SourceKind.Omt ? ResultConfig.OmtPreviewQuality : (settings?.PreferOmtPreviewStream ?? false)
        };
        _privUrlBox = new TextBox
        {
            Text = ResultConfig.Kind is SourceKind.Omt or SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls ? ResultConfig.Url : "",
            Watermark = "srt://IP:10000 또는 rtmp://... 또는 OMT 주소"
        };
        _srtLatencyBox = new TextBox { Text = (ResultConfig.SrtLatencyMs > 0 ? ResultConfig.SrtLatencyMs : 120).ToString(), Width = 90, Watermark = "120" };
        _srtStreamIdBox = new TextBox { Text = ResultConfig.SrtStreamId, Width = 170, Watermark = "Stream ID (선택)" };
        _srtPassBox = new TextBox { Text = ResultConfig.SrtPassphrase, Width = 190, PasswordChar = '•', Watermark = "Passphrase (선택)" };
        var srtRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new StackPanel { Children = { new TextBlock { Text = "Latency (ms)", FontSize = 11, Opacity = 0.75 }, _srtLatencyBox } },
                new StackPanel { Children = { new TextBlock { Text = "Stream ID", FontSize = 11, Opacity = 0.75 }, _srtStreamIdBox } },
                new StackPanel { Children = { new TextBlock { Text = "Passphrase", FontSize = 11, Opacity = 0.75 }, _srtPassBox } }
            }
        };
        _omtList.SelectionChanged += (_, _) => { if (_omtList.SelectedItem is string s && !s.StartsWith("(")) _privUrlBox.Text = s; };
        var rescanBtn = new Button { Content = isEn ? "Scan OMT" : "OMT 스캔" };
        rescanBtn.Click += (_, _) => _ = RefreshOmtAsync();
        var omtBox = new StackPanel { Spacing = 6, Children = { _omtList, _omtPreviewCheck } };

        void UpdateProtoVisibility()
        {
            bool isOmt = _rOmt.IsChecked == true;
            bool isSrt = _rSrt.IsChecked == true;
            omtBox.IsVisible = isOmt;
            rescanBtn.IsVisible = isOmt;
            srtRow.IsVisible = isSrt;
        }
        _rOmt.IsCheckedChanged += (_, _) => UpdateProtoVisibility();
        _rSrt.IsCheckedChanged += (_, _) => UpdateProtoVisibility();
        _rRtmp.IsCheckedChanged += (_, _) => UpdateProtoVisibility();
        _rHls.IsCheckedChanged += (_, _) => UpdateProtoVisibility();
        UpdateProtoVisibility();

        var privPanel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(8),
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _rOmt, _rSrt, _rRtmp, _rHls, rescanBtn } },
                omtBox,
                _privUrlBox,
                srtRow
            }
        };

        // Local Tab
        _localFileBox = new TextBox { Text = ResultConfig.Kind == SourceKind.Local ? ResultConfig.Url : "", Watermark = "/Users/.../video.mp4" };
        _localLoopCheck = new CheckBox { Content = "무한 반복 재생 (Loop)", IsChecked = ResultConfig.LocalLoop };
        var pickBtn = new Button { Content = "로컬 영상 파일 찾기..." };
        pickBtn.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "로컬 영상 선택", AllowMultiple = false });
            var path = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                _localFileBox.Text = path;
                if (string.IsNullOrWhiteSpace(_nameBox.Text) || _nameBox.Text.StartsWith("CH "))
                    _nameBox.Text = Path.GetFileNameWithoutExtension(path);
            }
        };
        var localPanel = new StackPanel { Spacing = 8, Margin = new Thickness(8), Children = { _localFileBox, pickBtn, _localLoopCheck } };

        _tabs = new TabControl
        {
            Items =
            {
                new TabItem { Header = "웹 스트리밍 / Web", Content = webPanel },
                new TabItem { Header = "네트워크 스트림 (OMT/SRT/RTMP/HLS)", Content = privPanel },
                new TabItem { Header = "로컬 영상 / Local", Content = localPanel }
            }
        };
        _tabs.SelectedIndex = ResultConfig.Kind switch
        {
            SourceKind.Omt or SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls => 1,
            SourceKind.Local => 2,
            _ => 0
        };

        var clearBtn = new Button { Content = "슬롯 비우기" };
        clearBtn.Click += (_, _) =>
        {
            ResultConfig.Kind = SourceKind.Empty;
            ResultConfig.PlatformLabel = "NONE";
            ResultConfig.Url = "";
            Close(true);
        };
        var cancelBtn = new Button { Content = "취소" };
        cancelBtn.Click += (_, _) => Close(false);
        var okBtn = new Button { Content = "적용", Background = Brush.Parse("#2563EB"), Foreground = Brushes.White, FontWeight = FontWeight.SemiBold };
        okBtn.Click += (_, _) => ApplyAndClose();

        var footer = new DockPanel { Margin = new Thickness(12, 8) };
        DockPanel.SetDock(clearBtn, Dock.Left);
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancelBtn, okBtn } };
        DockPanel.SetDock(rightBtns, Dock.Right);
        footer.Children.Add(clearBtn);
        footer.Children.Add(rightBtns);

        var topFields = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(12, 10, 12, 6),
            Children =
            {
                new TextBlock { Text = isEn ? "Display Name" : "표시 이름", FontWeight = FontWeight.SemiBold, FontSize = 12 },
                _nameBox,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = isEn ? "Volume Gain (0~200%):" : "볼륨 보정 (0~200%):", FontWeight = FontWeight.SemiBold, FontSize = 12 }, gainLabel } },
                _gainSlider
            }
        };

        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(topFields, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(topFields);
        root.Children.Add(footer);
        root.Children.Add(_tabs);
        Content = root;

        _ = RefreshOmtAsync();
    }

    private async Task RefreshOmtAsync()
    {
        _omtList.Items.Clear();
        _omtList.Items.Add("(LAN OMT 스캔 중...)");
        var list = await Task.Run(MacOmtDiscoveryService.DiscoverSources);
        _omtList.Items.Clear();
        if (list.Count == 0) _omtList.Items.Add("(LAN OMT 소스 미탐색 — 직접 URI 입력 가능)");
        else foreach (var s in list) _omtList.Items.Add(s);
    }

    private void ApplyAndClose()
    {
        ResultConfig.Name = string.IsNullOrWhiteSpace(_nameBox.Text) ? $"CH {ResultConfig.Index + 1}" : _nameBox.Text.Trim();
        ResultConfig.VolumeGain = (int)_gainSlider.Value;

        if (_tabs.SelectedIndex == 0)
        {
            var u = _webUrlBox.Text?.Trim() ?? "";
            ResultConfig.Kind = SourceKind.Web;
            ResultConfig.Url = u;
            ResultConfig.PlatformLabel = DetectPlatform(u, _webPlatform);
            ResultConfig.WebCropEnabled = _webCropCheck.IsChecked == true;
        }
        else if (_tabs.SelectedIndex == 1)
        {
            ResultConfig.Url = _privUrlBox.Text?.Trim() ?? "";
            if (_rSrt.IsChecked == true)
            {
                ResultConfig.Kind = SourceKind.Srt;
                ResultConfig.PlatformLabel = "SRT";
                ResultConfig.SrtLatencyMs = int.TryParse(_srtLatencyBox.Text, out int lat) ? Math.Clamp(lat, 20, 8000) : 120;
                ResultConfig.SrtStreamId = _srtStreamIdBox.Text?.Trim() ?? "";
                ResultConfig.SrtPassphrase = _srtPassBox.Text?.Trim() ?? "";
            }
            else if (_rRtmp.IsChecked == true) { ResultConfig.Kind = SourceKind.Rtmp; ResultConfig.PlatformLabel = "RTMP"; }
            else if (_rHls.IsChecked == true) { ResultConfig.Kind = SourceKind.Hls; ResultConfig.PlatformLabel = "HLS"; }
            else
            {
                ResultConfig.Kind = SourceKind.Omt;
                ResultConfig.PlatformLabel = "OMT";
                ResultConfig.OmtPreviewQuality = _omtPreviewCheck.IsChecked == true;
            }
        }
        else
        {
            ResultConfig.Kind = SourceKind.Local;
            ResultConfig.PlatformLabel = "LOCAL";
            ResultConfig.Url = _localFileBox.Text?.Trim() ?? "";
            var dir = !string.IsNullOrWhiteSpace(ResultConfig.Url) ? Path.GetDirectoryName(ResultConfig.Url) : null;
            if (!string.IsNullOrWhiteSpace(dir)) ResultConfig.LocalWatchFolder = dir;
            ResultConfig.LocalLoop = _localLoopCheck.IsChecked == true;
        }
        Close(true);
    }

    private static string DetectPlatform(string url, string fallback)
    {
        var l = url.ToLowerInvariant();
        if (l.Contains("youtube") || l.Contains("youtu.be")) return "YouTube";
        if (l.Contains("twitch")) return "Twitch";
        if (l.Contains("sooplive")) return "SOOP";
        if (l.Contains("kick.com")) return "Kick";
        if (l.Contains("x.com") || l.Contains("twitter")) return "X";
        if (l.Contains("facebook") || l.Contains("fb.watch")) return "Facebook";
        return fallback;
    }
}
