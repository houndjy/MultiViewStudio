using System.Windows;
using MultiViewStudio.Services;
using MultiViewStudio.Windows;

namespace MultiViewStudio;

public partial class App : Application
{
    public static bool IsDarkTheme { get; private set; } = true;

    public static void ApplyTheme(bool dark)
    {
        IsDarkTheme = dark;
        var dictUri = new Uri(dark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative);
        var newDict = new ResourceDictionary { Source = dictUri };

        if (Current.Resources.MergedDictionaries.Count > 0)
            Current.Resources.MergedDictionaries[0] = newDict;
        else
            Current.Resources.MergedDictionaries.Add(newDict);
    }

    private static bool _handlingUnhandledException;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            try
            {
                var logPath = System.IO.Path.Combine(EmbeddedRuntimeExtractor.AppDataRoot, "error.log");
                System.IO.File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {args.Exception}\n\n");
            }
            catch { }

            if (_handlingUnhandledException) return;
            _handlingUnhandledException = true;

            // Never call MessageBox synchronously inside a suspended dispatcher cycle
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
            {
                try
                {
                    MessageBox.Show($"예기치 않은 오류가 발생했습니다:\n{args.Exception.Message}",
                        "MultiView Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally
                {
                    _handlingUnhandledException = false;
                }
            });
        };

        var settings = PresetService.LoadSettings();
        ApplyTheme(settings.IsDarkTheme);

        // Prepare embedded WebView2 Fixed Version Runtime if needed (100% standalone offline support)
        SplashWindow? splash = null;
        if (EmbeddedRuntimeExtractor.NeedsWebView2Extraction(settings.PreferEmbeddedWebView2))
        {
            splash = new SplashWindow();
            splash.Show();
            await EmbeddedRuntimeExtractor.EnsureWebView2RuntimeAsync(
                settings.PreferEmbeddedWebView2,
                status => Dispatcher.Invoke(() => splash.UpdateStatus(status)));
        }

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
        splash?.Close();
    }
}
