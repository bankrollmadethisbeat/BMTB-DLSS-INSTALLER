using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using BMTB.FiveMDLSSInstaller.Models;
using Microsoft.Win32;

namespace BMTB.FiveMDLSSInstaller.Services;

/// The small launcher mark shown on library cards and filter chips. Always returns an
/// image: the launcher's own icon when it is installed, otherwise a drawn mark, so no
/// card is left with an empty or broken badge.
public static class LauncherIconService
{
    private const int StoreLogoDecodeWidth = 64;

    /// Microsoft Store launchers have no classic exe to read an icon from.
    private static readonly Dictionary<string, string> StorePackages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Xbox"] = "Microsoft.GamingApp_"
    };

    /// Brand colours for the lettered mark used when a launcher is not installed.
    private static readonly Dictionary<string, string> BrandColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Steam"] = "#1B2838", ["Epic"] = "#313131", ["GOG"] = "#86328A", ["Xbox"] = "#107C10",
        ["EA App"] = "#FF4747", ["Ubisoft"] = "#0070FF", ["Battle.net"] = "#148EFF", ["Rockstar"] = "#E8A317",
        ["Riot"] = "#D13639", ["Amazon"] = "#FF9900", ["itch.io"] = "#FA5C5C", ["Heroic"] = "#7A33E6",
        ["Legendary"] = "#4A4A4A", ["Humble"] = "#CC2929", ["Meta"] = "#0866FF", ["Wargaming"] = "#B3121C",
        ["Plarium"] = "#3D7BD9", ["FiveM"] = "#F40552"
    };

    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();

    public static ImageSource Get(string launcherName, string? detectedPath = null)
    {
        lock (Sync)
        {
            if (Cache.TryGetValue(launcherName, out var cached))
            {
                return cached;
            }
        }

        var icon = Resolve(launcherName, detectedPath);

        lock (Sync)
        {
            Cache[launcherName] = icon;
        }

        return icon;
    }

    private static ImageSource Resolve(string launcherName, string? detectedPath)
    {
        if (launcherName.Equals(GameLibraryService.OtherLauncher, StringComparison.OrdinalIgnoreCase))
        {
            return Glyph(GamepadGlyph);
        }

        if (launcherName.Equals(DiscoveredGame.ManualLauncher, StringComparison.OrdinalIgnoreCase))
        {
            return Glyph(FolderGlyph);
        }

        if (StorePackages.TryGetValue(launcherName, out var packagePrefix)
            && NativeIconService.LoadImage(FindStoreAppLogo(packagePrefix), StoreLogoDecodeWidth) is { } storeLogo)
        {
            return storeLogo;
        }

        var exe = GameLibraryService.ResolveLauncherExecutable(launcherName, detectedPath);
        return NativeIconService.Extract(exe) ?? Lettered(launcherName);
    }

    /// Finds the transparent ("unplated") app-list logo of an installed Store package.
    internal static string? FindStoreAppLogo(string packagePrefix)
    {
        var root = FindPackageRoot(packagePrefix);
        if (root is null)
        {
            return null;
        }

        try
        {
            var logo = XDocument.Load(Path.Combine(root, "AppxManifest.xml"))
                .Descendants()
                .Where(element => element.Name.LocalName == "VisualElements")
                .Select(element => element.Attribute("Square44x44Logo")?.Value)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

            return logo is null ? null : PickLogoVariant(root, logo);
        }
        catch
        {
            return null;
        }
    }

    /// Store packages ship one logo in several sizes and plates, e.g.
    /// Xbox_AppList.targetsize-256_altform-unplated.png. The transparent, large ones scale best.
    internal static string? PickLogoVariant(string packageRoot, string logo)
    {
        var folder = Path.GetDirectoryName(Path.Combine(packageRoot, logo));
        if (folder is null || !Directory.Exists(folder))
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(logo);
        var extension = Path.GetExtension(logo);
        string[] variants =
        {
            ".targetsize-256_altform-unplated", ".targetsize-96_altform-unplated", ".targetsize-48_altform-unplated",
            ".targetsize-256", ".targetsize-48", ".scale-200", ".scale-100", ""
        };

        return variants
            .Select(variant => Path.Combine(folder, name + variant + extension))
            .FirstOrDefault(File.Exists);
    }

    private static string? FindPackageRoot(string packagePrefix)
    {
        const string Packages =
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Packages);
            if (key is null)
            {
                return null;
            }

            // Skip resource-only "split" packages; the main one holds the manifest.
            return key.GetSubKeyNames()
                .Where(name => name.StartsWith(packagePrefix, StringComparison.OrdinalIgnoreCase)
                               && !name.Contains("_split.", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name =>
                {
                    using var package = key.OpenSubKey(name);
                    return package?.GetValue("PackageRootFolder") as string;
                })
                .FirstOrDefault(root => root is not null && File.Exists(Path.Combine(root, "AppxManifest.xml")));
        }
        catch
        {
            return null;
        }
    }

    /// 24x24 marks, even-odd filled so the inner shapes are cut out.
    private const string GamepadGlyph =
        "M7 6.5h10a4.5 4.5 0 0 1 4.4 3.6l1 5.3a2.9 2.9 0 0 1-5 2.4L15.6 16H8.4l-1.8 1.8a2.9 2.9 0 0 1-5-2.4l1-5.3A4.5 4.5 0 0 1 7 6.5z " +
        "M6.2 10h1.6v1.6h1.6v1.6H7.8v1.6H6.2v-1.6H4.6v-1.6h1.6z " +
        "M16.3 10a1.1 1.1 0 1 0 0 2.2a1.1 1.1 0 1 0 0-2.2z M18.5 12.3a1.1 1.1 0 1 0 0 2.2a1.1 1.1 0 1 0 0-2.2z";

    private const string FolderGlyph = "M2.6 5.4h6.2l1.8 2.2h10.8v11H2.6z";

    private static ImageSource Glyph(string data)
    {
        var geometry = Geometry.Parse(data);
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
        drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xB4, 0xBC, 0xC6)), null, geometry));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    /// A rounded square in the launcher's colour with its first letter.
    private static ImageSource Lettered(string launcherName)
    {
        var color = BrandColors.TryGetValue(launcherName, out var hex)
            ? (Color)ColorConverter.ConvertFromString(hex)
            : Color.FromRgb(0x3A, 0x43, 0x4E);
        var letter = string.IsNullOrWhiteSpace(launcherName)
            ? "?"
            : char.ToUpperInvariant(launcherName.Trim()[0]).ToString();

        var text = new FormattedText(
            letter,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            15,
            Brushes.White,
            1.0);
        var glyph = text.BuildGeometry(new Point((24 - text.Width) / 2, (24 - text.Height) / 2));

        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(
            new SolidColorBrush(color), null, new RectangleGeometry(new Rect(0, 0, 24, 24), 6, 6)));
        drawing.Children.Add(new GeometryDrawing(Brushes.White, null, glyph));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
