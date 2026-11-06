namespace BMTB.FiveMDLSSInstaller;

/// The only place GitHub coordinates live. Edit owner/repository before publishing.
/// No token, secret, or credential belongs in this file: the app uses anonymous
/// read-only access to a public repository.
public static class UpdateConfig
{
    public const string GitHubOwner = "bankrollmadethisbeat";
    public const string GitHubRepository = "BMTB-DLSS-INSTALLER";

    /// The release asset must be named exactly this.
    public const string ReleaseAssetName = "BMTB_FiveM_DLSS5_Installer.exe";

    public const string UserAgent = "BMTB-FiveM-DLSS5-Installer";
    public const string GitHubApiVersion = "2026-03-10";
    public const string UpdateChannel = "Stable";

    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(6);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(12);
    public static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);

    public static string LatestReleaseUrl =>
        $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepository}/releases/latest";

    /// False while the placeholders above are unedited, which keeps the app from
    /// firing pointless requests at a repository that does not exist.
    public static bool IsConfigured =>
        !GitHubOwner.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase)
        && !GitHubRepository.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase)
        && GitHubOwner.Length > 0
        && GitHubRepository.Length > 0;

    /// The download URL listed in a release must be this repository's own release
    /// download on github.com. A URL in a release JSON is not enough on its own to
    /// execute a file.
    public static bool IsTrustedAssetUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsPlainHttps(uri))
        {
            return false;
        }

        var releasePrefix = $"/{GitHubOwner}/{GitHubRepository}/releases/download/";
        return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
               && uri.AbsolutePath.StartsWith(releasePrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// github.com answers a release download with a redirect to its asset CDN. The
    /// final hop of the download must still be one of these hosts.
    public static bool IsTrustedDownloadHost(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || !IsPlainHttps(uri))
        {
            return false;
        }

        var host = uri.Host;
        return host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
               || host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
               || host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPlainHttps(Uri uri) =>
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo);
}
