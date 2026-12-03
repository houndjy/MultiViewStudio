using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MultiViewStudio.Engines;

namespace MultiViewStudio.Windows;

public partial class WebLoginWindow : Window
{
    private readonly bool _preferEmbedded;

    public WebLoginWindow(bool preferEmbedded)
    {
        _preferEmbedded = preferEmbedded;
        InitializeComponent();
        Loaded += WebLoginWindow_Loaded;
    }

    private async void WebLoginWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var env = await WebView2SharedEnvironment.GetOrCreateAsync(_preferEmbedded);
            await LoginWebView.EnsureCoreWebView2Async(env);
            WebView2SharedEnvironment.ApplySecuritySettings(LoginWebView.CoreWebView2);
            LoginWebView.CoreWebView2.SourceChanged += (_, _) =>
            {
                Dispatcher.Invoke(() => UrlBox.Text = LoginWebView.Source?.ToString() ?? "");
            };
            LoginWebView.CoreWebView2.Navigate("https://www.youtube.com");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"WebView2 초기화 실패: {ex.Message}", "MultiView Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void QuickNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url)
        {
            UrlBox.Text = url;
            NavigateTo(url);
        }
    }

    private void GoUrl_Click(object sender, RoutedEventArgs e) => NavigateTo(UrlBox.Text);

    private void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) NavigateTo(UrlBox.Text);
    }

    private void NavigateTo(string url)
    {
        if (LoginWebView.CoreWebView2 == null) return;
        url = url.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url;
        try { LoginWebView.CoreWebView2.Navigate(url); } catch { }
    }
}
