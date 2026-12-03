using System.Windows;

namespace MultiViewStudio.Windows;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
    }

    public void UpdateStatus(string text)
    {
        StatusText.Text = text;
    }
}
