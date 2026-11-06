using System.Text.Json.Serialization;

namespace BMTB.FiveMDLSSInstaller.Models;

public sealed record ReleaseAssetInfo(
    string Name,
    string DownloadUrl,
    long Size,
    /// SHA-256 reported by GitHub as "sha256:...", when present.
    string? Sha256);

public sealed record GitHubReleaseInfo(
    string TagName,
    string Version,
    string Title,
    string Notes,
    DateTimeOffset? PublishedAt,
    string HtmlUrl,
    ReleaseAssetInfo? Asset);

public enum UpdateCheckOutcome
{
    /// Nothing newer than the running build.
    UpToDate,

    /// A newer stable release with the expected asset is ready.
    UpdateAvailable,

    /// A newer release exists but the user chose to skip that version.
    Skipped,

    /// Newer release exists without the expected installer asset.
    MissingAsset,

    /// Anonymous API budget exhausted; do not retry until the reset time.
    RateLimited,

    /// Offline, DNS failure, timeout, bad JSON, 404 and similar.
    Failed
}

public sealed record UpdateCheckResult(
    UpdateCheckOutcome Outcome,
    GitHubReleaseInfo? Release,
    string? Message,
    DateTimeOffset? RetryAfterUtc)
{
    public static UpdateCheckResult UpToDate() => new(UpdateCheckOutcome.UpToDate, null, null, null);

    public static UpdateCheckResult Failed(string message) =>
        new(UpdateCheckOutcome.Failed, null, message, null);

    public bool HasUpdate => Outcome == UpdateCheckOutcome.UpdateAvailable && Release?.Asset is not null;
}

/// Cached in %LOCALAPPDATA%\BMTB\FiveMDLSS5\update-state.json so GitHub is not
/// contacted on every launch.
public sealed class UpdateState
{
    [JsonPropertyName("lastCheckedUtc")]
    public DateTimeOffset? LastCheckedUtc { get; set; }

    [JsonPropertyName("lastKnownVersion")]
    public string? LastKnownVersion { get; set; }

    /// Cached so a later launch can show UPDATE AVAILABLE without contacting GitHub again.
    [JsonPropertyName("lastKnownRelease")]
    public GitHubReleaseInfo? LastKnownRelease { get; set; }

    [JsonPropertyName("ignoredVersion")]
    public string? IgnoredVersion { get; set; }

    [JsonPropertyName("rateLimitResetUtc")]
    public DateTimeOffset? RateLimitResetUtc { get; set; }
}

public sealed record DownloadProgress(long BytesReceived, long? TotalBytes, double BytesPerSecond)
{
    public double? Percent => TotalBytes is > 0 ? BytesReceived * 100.0 / TotalBytes.Value : null;
}
