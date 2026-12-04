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
    private readonly TextBox _privUrlBox;
    private readonly RadioButton _rOmt;
    private readonly RadioButton _rSrt;
    private readonly RadioButton _rRtmp;
    private readonly TextBox _localFileBox;
    private readonly CheckBox _localLoopCheck;
    private string _webPlatform = "YouTube";

    public MacSourceDialog(int slotIndex, SlotConfig existing)
    {
        ResultConfig = existing.Clone();
        Title = $"CH {slotIndex + 1} 소스 설정";
        Width = 600;
        Height = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _nameBox = new TextBox { Text = ResultConfig.Name, Watermark = "표시 이름" };
        _gainSlider = new Slider { Minimum = 0, Maximum = 200, Value = ResultConfig.VolumeGain };

        // Web Tab
        _webUrlBox = new TextBox { Text = ResultConfig.Kind == SourceKind.Web ? ResultConfig.Url : "", Watermark = "https://..." };
        _webCropCheck = new CheckBox { Content = "웹 UI 크롭(영상만 확대)", IsChecked = ResultConfig.WebCropEnabled };
        var pills = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (p, u) in new[]
        {
            ("YouTube", "https://www.youtube.com/watch?v="),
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
        _rOmt = new RadioButton { Content = "OMT (LAN)", GroupName = "P", IsChecked = ResultConfig.Kind is SourceKind.Omt or SourceKind.Empty or SourceKind.Web or SourceKind.Local };
        _rSrt = new RadioButton { Content = "SRT", GroupName = "P", IsChecked = ResultConfig.Kind == SourceKind.Srt };
        _rRtmp = new RadioButton { Content = "RTMP", GroupName = "P", IsChecked = ResultConfig.Kind == SourceKind.Rtmp };
        _omtList = new ListBox { Height = 95 };
        _privUrlBox = new TextBox { Text = ResultConfig.Kind is SourceKind.Omt or SourceKind.Srt or SourceKind.Rtmp ? ResultConfig.Url : "", Watermark = "OMT:// 또는 srt:// 또는 rtmp://" };
        _omtList.SelectionChanged += (_, _) => { if (_omtList.SelectedItem is string s && !s.StartsWith("(")) _privUrlBox.Text = s; };
        var rescanBtn = new Button { Content = "OMT LAN 다시 스캔" };
        rescanBtn.Click += (_, _) => RefreshOmt();
        var privPanel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(8),
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _rOmt, _rSrt, _rRtmp, rescanBtn } },
                _omtList,
                _privUrlBox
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
                new TabItem { Header = "네트워크 스트림 (OMT/SRT/RTMP)", Content = privPanel },
                new TabItem { Header = "로컬 영상 / Local", Content = localPanel }
            }
        };
        _tabs.SelectedIndex = ResultConfig.Kind switch
        {
            SourceKind.Omt or SourceKind.Srt or SourceKind.Rtmp => 1,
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
                new TextBlock { Text = "표시 이름", FontWeight = FontWeight.SemiBold, FontSize = 12 },
                _nameBox,
                new TextBlock { Text = "볼륨 보정 (0~200%)", FontWeight = FontWeight.SemiBold, FontSize = 12 },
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

        RefreshOmt();
    }

    private void RefreshOmt()
    {
        _omtList.Items.Clear();
        var list = MacOmtDiscoveryService.DiscoverSources();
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
            if (_rSrt.IsChecked == true) { ResultConfig.Kind = SourceKind.Srt; ResultConfig.PlatformLabel = "SRT"; }
            else if (_rRtmp.IsChecked == true) { ResultConfig.Kind = SourceKind.Rtmp; ResultConfig.PlatformLabel = "RTMP"; }
            else { ResultConfig.Kind = SourceKind.Omt; ResultConfig.PlatformLabel = "OMT"; }
        }
        else
        {
            ResultConfig.Kind = SourceKind.Local;
            ResultConfig.PlatformLabel = "LOCAL";
            ResultConfig.Url = _localFileBox.Text?.Trim() ?? "";
            ResultConfig.LocalWatchFolder = Path.GetDirectoryName(ResultConfig.Url) ?? ResultConfig.LocalWatchFolder;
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
