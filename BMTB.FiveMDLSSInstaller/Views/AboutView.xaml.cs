using System.Windows;
using System.Windows.Controls;

namespace BMTB.FiveMDLSSInstaller.Views;

public partial class AboutView : UserControl
{
    public AboutView()
    {
        InitializeComponent();
        IsVisibleChanged += OnIsVisibleChanged;
    }

    // Focus inside the panel can scroll it before the user sees it, which makes a
    // freshly opened dialog look like it is missing its first line.
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            Scroller.ScrollToTop();
        }
    }
}
