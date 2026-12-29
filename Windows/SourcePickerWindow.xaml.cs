using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MultiViewStudio.Models;
using MultiViewStudio.Services;

namespace MultiViewStudio.Windows;

public partial class SourcePickerWindow : Window
{
    public SlotConfig ResultConfig { get; private set; }
    private string _webPlatform = "YouTube";

    public SourcePickerWindow(int slotIndex, SlotConfig existing, AppSettings? settings = null)
    {
        InitializeComponent();
        ResultConfig = existing.Clone();
        TitleText.Text = $"CH {slotIndex + 1} 소스 설정";

        NameInput.Text = ResultConfig.Name;
        GainSlider.Value = ResultConfig.VolumeGain;
        GainLabel.Text = $"{ResultConfig.VolumeGain}%";

        // Populate fields
        _webPlatform = string.IsNullOrWhiteSpace(ResultConfig.PlatformLabel) || ResultConfig.Kind != SourceKind.Web
            ? "YouTube" : ResultConfig.PlatformLabel;
        WebUrlInput.Text = ResultConfig.Kind == SourceKind.Web ? ResultConfig.Url : "";
        WebCropCheck.IsChecked = ResultConfig.WebCropEnabled;
        WebSessionCheck.IsChecked = ResultConfig.UseSharedWebSession;

        PrivateUrlInput.Text = ResultConfig.Kind is SourceKind.Ndi or SourceKind.Omt or SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls ? ResultConfig.Url : "";
        OmtPreviewCheck.IsChecked = ResultConfig.Kind == SourceKind.Omt ? ResultConfig.OmtPreviewQuality : (settings?.PreferOmtPreviewStream ?? false);
        NdiLowBwCheck.IsChecked = ResultConfig.Kind == SourceKind.Ndi ? ResultConfig.NdiLowBandwidth : (settings?.PreferNdiLowBandwidth ?? false);
        SrtLatencyInput.Text = ResultConfig.SrtLatencyMs.ToString();
        SrtStreamIdInput.Text = ResultConfig.SrtStreamId;
        // Decrypt DPAPI-protected passphrase only when editing this slot
        SrtPassphraseInput.Text = SecretProtector.Unprotect(ResultConfig.SrtPassphrase);
        SlotBlackAlertCheck.IsChecked = ResultConfig.EnableBlackAlert;

        LocalFolderInput.Text = string.IsNullOrWhiteSpace(ResultConfig.LocalWatchFolder)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            : ResultConfig.LocalWatchFolder;
        LocalFileInput.Text = ResultConfig.Kind == SourceKind.Local ? ResultConfig.Url : "";
        LocalLoopCheck.IsChecked = ResultConfig.LocalLoop;
        LocalAutoNextCheck.IsChecked = !ResultConfig.LocalLoop && ResultConfig.LocalAutoNext;
        LocalLoopCheck.Checked += (_, _) => LocalAutoNextCheck.IsChecked = false;
        LocalAutoNextCheck.Checked += (_, _) => LocalLoopCheck.IsChecked = false;

        if (L10n.IsEn)
        {
            Title = $"CH {slotIndex + 1} Source Settings";
            TitleText.Text = $"CH {slotIndex + 1} Source Settings";
            TabNetwork.Header = "Network Streams (NDI / OMT / SRT / RTMP)";
            SlotBlackAlertCheck.Content = "Enable Black Detection";
            WebBlackExcludedNote.Text = "ℹ Web (WebView2) slots are excluded from full-black detection.";
        }

        // Select initial tab
        switch (ResultConfig.Kind)
        {
            case SourceKind.Ndi:
                SourceTabs.SelectedIndex = 1;
                RadioNdi.IsChecked = true;
                break;
            case SourceKind.Omt:
                SourceTabs.SelectedIndex = 1;
                RadioOmt.IsChecked = true;
                break;
            case SourceKind.Srt:
                SourceTabs.SelectedIndex = 1;
                RadioSrt.IsChecked = true;
                break;
            case SourceKind.Rtmp:
                SourceTabs.SelectedIndex = 1;
                RadioRtmp.IsChecked = true;
                break;
            case SourceKind.Hls:
                SourceTabs.SelectedIndex = 1;
                RadioHls.IsChecked = true;
                break;
            case SourceKind.Local:
                SourceTabs.SelectedIndex = 2;
                RadioOmt.IsChecked = true;
                break;
            default:
                SourceTabs.SelectedIndex = 0;
                RadioOmt.IsChecked = true;
                break;
        }

        _ = RefreshOmtListAsync();
        _ = RefreshNdiListAsync();
    }

    private async Task RefreshNdiListAsync()
    {
        NdiSourceList.Items.Clear();
        NdiSourceList.Items.Add(L10n.T("(LAN NDI 소스 스캔 중...)", "(Scanning LAN NDI sources...)"));
        var (available, sources) = await Task.Run(() =>
        {
            bool avail = Engines.NdiRuntime.IsAvailable;
            var list = avail ? Engines.NdiRuntime.DiscoverSources(900) : new List<string>();
            return (avail, list);
        });

        if (!IsLoaded && !IsVisible) return;
        NdiSourceList.Items.Clear();
        if (!available)
        {
            NdiStatusLabel.Text = L10n.T("NDI Runtime 미감지 (설치 또는 DLL 배치 필요)", "NDI Runtime not found (install NDI Runtime or place DLL)");
            NdiSourceList.Items.Add(L10n.T("(NDI Runtime이 설치되어 있지 않습니다 — ndi.video에서 무료 NDI Runtime 설치 시 자동 인식)", "(NDI Runtime not installed — install from ndi.video for auto-discovery)"));
            return;
        }
        NdiStatusLabel.Text = L10n.T("LAN NDI 자동 탐색 (런타임 감지됨 ✓)", "LAN NDI Discovery (Runtime Detected ✓)");
        if (sources.Count == 0)
            NdiSourceList.Items.Add(L10n.T("(LAN에서 탐색된 NDI 소스가 없습니다 — 송출 PC 확인 후 다시 스캔)", "(No LAN NDI sources found — check sender and rescan)"));
        else
            foreach (var s in sources) NdiSourceList.Items.Add(s);
    }

    private void RescanNdi_Click(object sender, RoutedEventArgs e) => _ = RefreshNdiListAsync();

    private void NdiSourceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NdiSourceList.SelectedItem is string s && !s.StartsWith("("))
        {
            PrivateUrlInput.Text = s;
        }
    }

    private async Task RefreshOmtListAsync()
    {
        OmtSourceList.Items.Clear();
        OmtSourceList.Items.Add(L10n.T("(LAN OMT 소스 스캔 중...)", "(Scanning LAN OMT sources...)"));
        var sources = await Task.Run(OmtDiscoveryService.DiscoverSources);
        if (!IsLoaded && !IsVisible) return;
        OmtSourceList.Items.Clear();
        if (sources.Count == 0)
        {
            OmtSourceList.Items.Add(L10n.T("(LAN에서 탐색된 OMT 소스가 없습니다 — 송출 PC가 켜져 있는지 확인하거나 아래에 직접 입력)", "(No LAN OMT sources found — verify sender or enter URI manually)"));
        }
        else
        {
            foreach (var s in sources) OmtSourceList.Items.Add(s);
        }
    }

    private void RescanOmt_Click(object sender, RoutedEventArgs e) => _ = RefreshOmtListAsync();

    private void OmtSourceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OmtSourceList.SelectedItem is string s && !s.StartsWith("("))
        {
            PrivateUrlInput.Text = s;
            if (string.IsNullOrWhiteSpace(NameInput.Text) || NameInput.Text.StartsWith("CH "))
                NameInput.Text = s;
        }
    }

    private void GainSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GainLabel != null) GainLabel.Text = $"{(int)GainSlider.Value}%";
    }

    private void WebPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            var parts = tag.Split('|');
            _webPlatform = parts[0];
            if (parts.Length > 1) WebUrlInput.Text = parts[1];
        }
    }

    private void ProtoRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (OmtBox == null || SrtBox == null || NdiBox == null) return;
        NdiBox.Visibility = RadioNdi.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        OmtBox.Visibility = RadioOmt.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SrtBox.Visibility = RadioSrt.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "로컬 영상 감시 폴더 선택" };
        if (dlg.ShowDialog() == true)
            LocalFolderInput.Text = dlg.FolderName;
    }

    private void BrowseVideo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "로컬 영상 파일 선택",
            Filter = "영상 파일|*.mp4;*.mov;*.mkv;*.ts;*.m2ts;*.avi;*.webm;*.wmv;*.flv|모든 파일|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            LocalFileInput.Text = dlg.FileName;
            LocalFolderInput.Text = Path.GetDirectoryName(dlg.FileName) ?? LocalFolderInput.Text;
            if (string.IsNullOrWhiteSpace(NameInput.Text) || NameInput.Text.StartsWith("CH "))
                NameInput.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
        }
    }

    private static string DetectWebPlatform(string url, string fallback)
    {
        var low = url.ToLowerInvariant();
        if (low.Contains("youtube.com") || low.Contains("youtu.be")) return "YouTube";
        if (low.Contains("twitch.tv")) return "Twitch";
        if (low.Contains("sooplive") || low.Contains("afreecatv")) return "SOOP";
        if (low.Contains("kick.com")) return "Kick";
        if (low.Contains("x.com") || low.Contains("twitter.com")) return "X";
        if (low.Contains("facebook.com") || low.Contains("fb.watch")) return "Facebook";
        return fallback;
    }

    private void ClearSlot_Click(object sender, RoutedEventArgs e)
    {
        ResultConfig.Kind = SourceKind.Empty;
        ResultConfig.PlatformLabel = "NONE";
        ResultConfig.Url = "";
        ResultConfig.Name = $"CH {ResultConfig.Index + 1}";
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        ResultConfig.Name = string.IsNullOrWhiteSpace(NameInput.Text) ? $"CH {ResultConfig.Index + 1}" : NameInput.Text.Trim();
        ResultConfig.VolumeGain = (int)GainSlider.Value;
        ResultConfig.EnableBlackAlert = SlotBlackAlertCheck.IsChecked == true;

        if (SourceTabs.SelectedIndex == 0)
        {
            var url = WebUrlInput.Text.Trim();
            ResultConfig.Kind = SourceKind.Web;
            ResultConfig.Url = url;
            ResultConfig.PlatformLabel = DetectWebPlatform(url, _webPlatform);
            ResultConfig.WebCropEnabled = WebCropCheck.IsChecked == true;
            ResultConfig.UseSharedWebSession = WebSessionCheck.IsChecked == true;
        }
        else if (SourceTabs.SelectedIndex == 1)
        {
            ResultConfig.Url = PrivateUrlInput.Text.Trim();
            if (RadioNdi.IsChecked == true)
            {
                ResultConfig.Kind = SourceKind.Ndi;
                ResultConfig.PlatformLabel = "NDI";
                ResultConfig.NdiLowBandwidth = NdiLowBwCheck.IsChecked == true;
            }
            else if (RadioOmt.IsChecked == true)
            {
                ResultConfig.Kind = SourceKind.Omt;
                ResultConfig.PlatformLabel = "OMT";
                ResultConfig.OmtPreviewQuality = OmtPreviewCheck.IsChecked == true;
            }
            else if (RadioSrt.IsChecked == true)
            {
                ResultConfig.Kind = SourceKind.Srt;
                ResultConfig.PlatformLabel = "SRT";
                ResultConfig.SrtLatencyMs = int.TryParse(SrtLatencyInput.Text, out int lat) ? Math.Clamp(lat, 20, 8000) : 120;
                ResultConfig.SrtStreamId = SrtStreamIdInput.Text.Trim();
                // Immediately protect passphrase with DPAPI before keeping in memory
                var rawPass = SrtPassphraseInput.Text.Trim();
                ResultConfig.SrtPassphrase = string.IsNullOrEmpty(rawPass) ? string.Empty : SecretProtector.Protect(rawPass);
            }
            else if (RadioHls.IsChecked == true)
            {
                ResultConfig.Kind = SourceKind.Hls;
                ResultConfig.PlatformLabel = "HLS";
            }
            else
            {
                ResultConfig.Kind = SourceKind.Rtmp;
                ResultConfig.PlatformLabel = "RTMP";
            }
        }
        else
        {
            ResultConfig.Kind = SourceKind.Local;
            ResultConfig.PlatformLabel = "LOCAL";
            ResultConfig.LocalWatchFolder = LocalFolderInput.Text.Trim();
            ResultConfig.Url = LocalFileInput.Text.Trim();
            ResultConfig.LocalLoop = LocalLoopCheck.IsChecked == true;
            ResultConfig.LocalAutoNext = !ResultConfig.LocalLoop && LocalAutoNextCheck.IsChecked == true;
        }

        DialogResult = true;
    }
}
