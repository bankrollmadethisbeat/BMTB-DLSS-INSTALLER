using System.Xml.Linq;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Finds artwork that launchers already keep on disk. Nothing is downloaded.
public static class GameArtworkService
{
    /// Steam's capsule art, best fit for a wide card first. Recent clients keep each file in
    /// librarycache\APPID\ (sometimes one hash folder deeper); older ones used flat
    /// librarycache\APPID_header.jpg names.
    private static readonly string[] SteamBannerNames =
    {
        "library_header.jpg", "header.jpg", "library_hero.jpg"
    };

    private static readonly string[] SteamLegacyBannerSuffixes =
    {
        "_header.jpg", "_library_hero.jpg"
    };

    public static string? FindBanner(string? steamRoot, string? steamAppId, string? executablePath)
    {
        if (!string.IsNullOrWhiteSpace(steamAppId))
        {
            var steam = FindSteamBanner(steamRoot, steamAppId);
            if (steam is not null)
            {
                return steam;
            }
        }

        return FindXboxPackageImage(executablePath, "SplashScreenImage");
    }

    public static string? FindSteamBanner(string? steamRoot, string steamAppId)
    {
        if (string.IsNullOrWhiteSpace(steamRoot) || !steamAppId.All(char.IsAsciiDigit))
        {
            return null;
        }

        try
        {
            var cache = Path.Combine(steamRoot, "appcache", "librarycache");
            var appFolder = Path.Combine(cache, steamAppId);

            if (Directory.Exists(appFolder))
            {
                var hashFolders = Directory.GetDirectories(appFolder);
                foreach (var name in SteamBannerNames)
                {
                    var direct = Path.Combine(appFolder, name);
                    if (File.Exists(direct))
                    {
                        return direct;
                    }

                    foreach (var folder in hashFolders)
                    {
                        var nested = Path.Combine(folder, name);
                        if (File.Exists(nested))
                        {
                            return nested;
                        }
                    }
                }
            }

            foreach (var suffix in SteamLegacyBannerSuffixes)
            {
                var legacy = Path.Combine(cache, steamAppId + suffix);
                if (File.Exists(legacy))
                {
                    return legacy;
                }
            }
        }
        catch
        {
            // Unreadable cache: the card falls back to the game icon.
        }

        return null;
    }

    /// Reads an image named in the ShellVisuals of the MicrosoftGame.config that sits in
    /// the executable's folder or one of its parents (Xbox / Game Pass packages).
    public static string? FindXboxPackageImage(string? executablePath, string attribute)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        try
        {
            var directory = new FileInfo(executablePath).Directory;
            for (var depth = 0; directory is not null && depth < 5; depth++, directory = directory.Parent)
            {
                var config = Path.Combine(directory.FullName, "MicrosoftGame.config");
                if (!File.Exists(config))
                {
                    continue;
                }

                var image = XDocument.Load(config)
                    .Descendants()
                    .FirstOrDefault(element => element.Name.LocalName == "ShellVisuals")
                    ?.Attribute(attribute)?.Value;
                if (string.IsNullOrWhiteSpace(image))
                {
                    return null;
                }

                var path = Path.GetFullPath(Path.Combine(directory.FullName, image));
                return PathSafety.IsUnder(directory.FullName, path) && File.Exists(path) ? path : null;
            }
        }
        catch
        {
            // A broken package config just means no artwork.
        }

        return null;
    }
}
