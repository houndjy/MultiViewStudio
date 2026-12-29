using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MultiViewStudio.Windows;

/// <summary>
/// Semi-transparent owned floating HUD shown at top-center during true fullscreen (F11) when CleanView is off.
/// Using an owned transparent Window bypasses WPF HwndHost/WebView2 airspace clipping so the clock, On-Air timer,
/// and active audio tally remain crisp above all embedded WebView2 and libmpv video surfaces.
/// </summary>
public sealed class FullscreenHudWindow : Window
{
    private readonly TextBlock _clockText;
    private readonly TextBlock _timerText;
    private readonly Border _timerPill;
    private readonly TextBlock _audioText;
    private readonly Border _audioPill;

    public event Action? TimerToggleRequested;
    public event Action? TimerResetRequested;

    public FullscreenHudWindow(Window owner)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Topmost = true;

        _clockText = new TextBlock
        {
            Text = "00:00:00",
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        };

        _timerText = new TextBlock
        {
            Text = "⏱ 00:00:00",
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        };

        _timerPill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(140, 32, 42, 62)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(160, 71, 85, 105)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(8, 0, 8, 0),
            Cursor = Cursors.Hand,
            ToolTip = "좌클릭: 타이머 시작/일시정지 | 우클릭: 리셋",
            Child = _timerText
        };
        _timerPill.MouseLeftButtonUp += (_, e) => { TimerToggleRequested?.Invoke(); e.Handled = true; };
        _timerPill.MouseRightButtonUp += (_, e) => { TimerResetRequested?.Invoke(); e.Handled = true; };

        _audioText = new TextBlock
        {
            Text = "🔇 음소거",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            MaxWidth = 220,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        _audioPill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(140, 32, 42, 62)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(180, 71, 85, 105)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 2, 8, 2),
            Child = _audioText
        };

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(new TextBlock { Text = "🕒 ", FontSize = 12, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(_clockText);
        panel.Children.Add(_timerPill);
        panel.Children.Add(_audioPill);

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(205, 13, 18, 29)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(180, 51, 65, 85)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 5, 12, 5),
            Child = panel
        };
    }

    public void UpdateClockAndTimer(string clockText, string timerText, bool running)
    {
        if (_clockText.Text != clockText) _clockText.Text = clockText;
        if (_timerText.Text != timerText) _timerText.Text = timerText;
        _timerPill.Background = running
            ? new SolidColorBrush(Color.FromArgb(220, 37, 99, 235))
            : new SolidColorBrush(Color.FromArgb(140, 32, 42, 62));
    }

    public void UpdateAudioTally(string audioText, bool isActive)
    {
        if (_audioText.Text != audioText) _audioText.Text = audioText;
        _audioPill.Background = isActive
            ? new SolidColorBrush(Color.FromArgb(205, 22, 163, 74))
            : new SolidColorBrush(Color.FromArgb(140, 32, 42, 62));
        _audioPill.BorderBrush = isActive
            ? new SolidColorBrush(Color.FromArgb(230, 34, 197, 94))
            : new SolidColorBrush(Color.FromArgb(180, 71, 85, 105));
    }

    public void RepositionOverOwner()
    {
        if (Owner == null || !IsVisible) return;
        try
        {
            UpdateLayout();
            var pt = Owner.PointToScreen(new Point(0, 0));
            var source = PresentationSource.FromVisual(Owner);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            double ownerLeftDip = pt.X / dpiX;
            double ownerTopDip = pt.Y / dpiY;
            Left = ownerLeftDip + Math.Max(8, (Owner.ActualWidth - ActualWidth) / 2.0);
            Top = ownerTopDip + 8;
        }
        catch { }
    }
}
