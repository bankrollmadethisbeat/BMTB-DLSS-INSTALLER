using System.Windows;
using System.Windows.Input;

namespace BMTB.FiveMDLSSInstaller;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Text branding is used when the artwork is not present.
        if (Branding.Logo is not null)
        {
            TitleLogo.Source = Branding.Logo;
            BrandLogo.Source = Branding.Logo;
            Icon = Branding.Logo;
        }
        else
        {
            TitleLogo.Visibility = Visibility.Collapsed;
            BrandLogo.Visibility = Visibility.Collapsed;
        }

        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainViewModel { IsDebugBuild: true })
        {
            Width = 1120;
            Height = 760;
            MinWidth = 980;
            MinHeight = 660;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
