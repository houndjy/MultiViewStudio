using System.Windows;
using System.Windows.Controls;
using MultiViewStudio.Models;
using MultiViewStudio.Services;

namespace MultiViewStudio.Windows;

public partial class SettingsWindow : Window
{
    public AppSettings Settings { get; }

    public SettingsWindow(AppSettings current)
    {
        InitializeComponent();
        Settings = new AppSettings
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
            AudioOutputDeviceId = current.AudioOutputDeviceId,
            AudioOutputDeviceName = current.AudioOutputDeviceName,
            EnableGlobalHotkeys = current.EnableGlobalHotkeys,
            EnableLoudnessNormalize = current.EnableLoudnessNormalize,
            HardwareDecoder = current.HardwareDecoder,
            WebMaxQualityMulti = current.WebMaxQualityMulti,
            LimitMultiViewFpsTo30 = current.LimitMultiViewFpsTo30,
            PreferOmtPreviewStream = current.PreferOmtPreviewStream,
            PreferNdiLowBandwidth = current.PreferNdiLowBandwidth,
            PreferEmbeddedWebView2 = current.PreferEmbeddedWebView2,
            AutoReconnectSeconds = current.AutoReconnectSeconds,
            SilenceAlertThresholdDb = current.SilenceAlertThresholdDb,
            SilenceAlertDurationSec = current.SilenceAlertDurationSec,
            EnableFreezeAlert = current.EnableFreezeAlert,
            EnableBlackAlert = current.EnableBlackAlert,
            BlackAlertDurationSec = current.BlackAlertDurationSec,
            AutoSnapshotOnBlack = current.AutoSnapshotOnBlack,
            ShowVuMeters = current.ShowVuMeters,
            EnableHttpApi = current.EnableHttpApi,
            HttpApiPort = current.HttpApiPort,
            HttpApiKey = current.HttpApiKey,
            UseInPrivateWebMode = current.UseInPrivateWebMode,
            ClearWebSessionOnExit = current.ClearWebSessionOnExit
        };

        var devices = AudioDeviceService.GetOutputDevices();
        AudioDeviceCombo.ItemsSource = devices;
        AudioDeviceCombo.SelectedItem = devices.FirstOrDefault(d => d.Id == Settings.AudioOutputDeviceId) ?? devices[0];

        LanguageCombo.SelectedIndex = string.Equals(Settings.Language, "en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        GlobalHotkeyCheck.IsChecked = Settings.EnableGlobalHotkeys;
        LoudnessNormCheck.IsChecked = Settings.EnableLoudnessNormalize;
        ShowClockCheck.IsChecked = Settings.ShowClock;

        foreach (ComboBoxItem item in HwDecCombo.Items)
        {
            if (string.Equals(item.Tag as string, Settings.HardwareDecoder, StringComparison.OrdinalIgnoreCase))
            {
                HwDecCombo.SelectedItem = item;
                break;
            }
        }
        if (HwDecCombo.SelectedIndex < 0) HwDecCombo.SelectedIndex = 0;

        LimitFpsCheck.IsChecked = Settings.LimitMultiViewFpsTo30;
        OmtPreviewPrefCheck.IsChecked = Settings.PreferOmtPreviewStream;
        NdiLowBwPrefCheck.IsChecked = Settings.PreferNdiLowBandwidth;
        PreferEmbeddedWv2Check.IsChecked = Settings.PreferEmbeddedWebView2;

        ReconnectSecInput.Text = Settings.AutoReconnectSeconds.ToString();
        SilenceDbInput.Text = Settings.SilenceAlertThresholdDb.ToString();
        SilenceSecInput.Text = Settings.SilenceAlertDurationSec.ToString();
        BlackSecInput.Text = Math.Clamp(Settings.BlackAlertDurationSec, 1.0, 30.0).ToString("0.#");
        FreezeAlertCheck.IsChecked = Settings.EnableFreezeAlert;
        BlackAlertCheck.IsChecked = Settings.EnableBlackAlert;
        AutoSnapshotBlackCheck.IsChecked = Settings.AutoSnapshotOnBlack;
        ShowVuCheck.IsChecked = Settings.ShowVuMeters;

        HttpApiCheck.IsChecked = Settings.EnableHttpApi;
        HttpPortInput.Text = Settings.HttpApiPort.ToString();
        HttpApiKeyInput.Text = Settings.HttpApiKey;
        InPrivateCheck.IsChecked = Settings.UseInPrivateWebMode;
        ClearOnExitCheck.IsChecked = Settings.ClearWebSessionOnExit;

        if (L10n.IsEn)
        {
            Title = "Settings — MultiView Studio";
            TabAudio.Header = "Audio & Hotkeys";
            TabPerf.Header = "Performance & Decode";
            TabAlerts.Header = "Stability & Alerts";
            TabExternal.Header = "API & Web Sessions";
            AutoSnapshotBlackCheck.Content = "Auto-save PNG snapshot on Black Screen (Manual: F12)";
            BtnOpenSnapshots.Content = "Snapshots Folder";
            BtnOpenLogs.Content = "Logs Folder";
        }

        // One-line runtime/engine readiness check
        bool hasSrt = Engines.SrtStatsBridge.FindLibraryDirectory() != null;
        bool hasMpv = System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"));
        bool hasOmt = System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "libomt.dll"));
        bool hasNdi = Engines.NdiRuntime.IsAvailable;
        bool hasWv2 = EmbeddedRuntimeExtractor.GetExtractedWebView2ExecutableFolder() != null || EmbeddedRuntimeExtractor.IsSystemWebView2Available();
        RuntimeDiagText.Text = $"libsrt {(hasSrt ? "✓" : "✗")} · libmpv {(hasMpv ? "✓" : "✗")} · OMT {(hasOmt ? "✓" : "✗")} · NDI {(hasNdi ? "✓" : "✗")} · WebView2 {(hasWv2 ? "✓" : "✗")}";
    }

    private void OpenBlackLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = BlackEventLogger.LogDirectory,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void OpenSnapshots_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = SnapshotService.SnapshotRootDirectory,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void OpenLoginWindow_Click(object sender, RoutedEventArgs e)
    {
        var win = new WebLoginWindow(Settings.PreferEmbeddedWebView2, InPrivateCheck.IsChecked == true) { Owner = this };
        win.Show();
    }

    private async void ClearWebSession_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("모든 웹 플랫폼(YouTube, X, Facebook, SOOP, Twitch, Kick)의 로그인 세션과 쿠키를 삭제하시겠습니까?",
            "웹 세션 초기화", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        bool cleared = await Engines.WebView2SharedEnvironment.ClearAllWebSessionDataAsync();
        MessageBox.Show(cleared
            ? "모든 웹 로그인 세션과 쿠키를 삭제했습니다. 웹 슬롯을 새로고침하면 로그아웃이 적용됩니다."
            : "활성 웹 슬롯이 없어 즉시 삭제하지 못했습니다. 웹 슬롯을 하나 연 뒤 다시 시도하거나, 앱 종료 후 %LOCALAPPDATA%\\MultiViewStudio\\WebView2Profile 폴더를 삭제해 주세요.",
            "웹 세션 초기화", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (AudioDeviceCombo.SelectedItem is AudioOutputDeviceInfo dev)
        {
            Settings.AudioOutputDeviceId = dev.Id;
            Settings.AudioOutputDeviceName = dev.FriendlyName;
        }
        if (LanguageCombo.SelectedItem is ComboBoxItem langItem && langItem.Tag is string langCode)
            Settings.Language = langCode;

        Settings.EnableGlobalHotkeys = GlobalHotkeyCheck.IsChecked == true;
        Settings.EnableLoudnessNormalize = LoudnessNormCheck.IsChecked == true;
        Settings.ShowClock = ShowClockCheck.IsChecked == true;

        if (HwDecCombo.SelectedItem is ComboBoxItem hwItem && hwItem.Tag is string hw)
            Settings.HardwareDecoder = hw;

        Settings.LimitMultiViewFpsTo30 = LimitFpsCheck.IsChecked == true;
        Settings.PreferOmtPreviewStream = OmtPreviewPrefCheck.IsChecked == true;
        Settings.PreferNdiLowBandwidth = NdiLowBwPrefCheck.IsChecked == true;
        Settings.PreferEmbeddedWebView2 = PreferEmbeddedWv2Check.IsChecked == true;

        Settings.AutoReconnectSeconds = int.TryParse(ReconnectSecInput.Text, out int rc) ? Math.Clamp(rc, 0, 120) : 3;
        Settings.SilenceAlertThresholdDb = int.TryParse(SilenceDbInput.Text, out int db) ? Math.Clamp(db, -90, 0) : -60;
        Settings.SilenceAlertDurationSec = int.TryParse(SilenceSecInput.Text, out int ssec) ? Math.Clamp(ssec, 1, 60) : 1;
        Settings.BlackAlertDurationSec = double.TryParse(BlackSecInput.Text, out double bsec) ? Math.Clamp(bsec, 1.0, 30.0) : 3.0;
        Settings.EnableFreezeAlert = FreezeAlertCheck.IsChecked == true;
        Settings.EnableBlackAlert = BlackAlertCheck.IsChecked == true;
        Settings.AutoSnapshotOnBlack = AutoSnapshotBlackCheck.IsChecked == true;
        Settings.ShowVuMeters = ShowVuCheck.IsChecked == true;

        Settings.EnableHttpApi = HttpApiCheck.IsChecked == true;
        Settings.HttpApiPort = int.TryParse(HttpPortInput.Text, out int port) && port is >= 1024 and <= 65535 ? port : 8090;
        Settings.HttpApiKey = HttpApiKeyInput.Text.Trim();
        Settings.UseInPrivateWebMode = InPrivateCheck.IsChecked == true;
        Settings.ClearWebSessionOnExit = ClearOnExitCheck.IsChecked == true;
        Settings.Normalize();

        DialogResult = true;
    }
}
