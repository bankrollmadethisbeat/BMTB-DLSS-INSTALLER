using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BMTB.FiveMDLSSInstaller;

/// Loads optional artwork. A missing asset never breaks the build or the window.
public static class Branding
{
    private static readonly Lazy<ImageSource?> LazyLogo = new(() => LoadPacked("Assets/BMTB.png"));
    private static readonly Lazy<ImageSource?> LazyMissingGameIcon = new(() => LoadPacked("Assets/MissingGameIcon.png"));

    public static ImageSource? Logo => LazyLogo.Value;

    public static ImageSource? MissingGameIcon => LazyMissingGameIcon.Value;

    public static bool HasLogo => Logo is not null;

    private static ImageSource? LoadPacked(string relativePath)
    {
        try
        {
            var uri = new Uri("pack://application:,,,/" + relativePath, UriKind.Absolute);
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = uri;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}
