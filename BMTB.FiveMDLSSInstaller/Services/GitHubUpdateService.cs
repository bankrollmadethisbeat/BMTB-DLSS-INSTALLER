using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

#if DEBUG
public enum UpdateSimulation
{
    Off,
    UpToDate,
    UpdateAvailable,
    Offline,
    HashFailure,
    MissingAsset,
    RateLimited
}
#endif

/// Anonymous, read-only access to the public GitHub Releases API. No token is
/// embedded, only stable releases are considered, and every failure is non-fatal:
/// the installer keeps working with no internet at all.
public sealed class GitHubUpdateService
{
    private readonly LoggingService _log;
    private readonly UpdateStateStore _state;
    private readonly HttpClient _http;

    public GitHubUpdateService(LoggingService log, UpdateStateStore state, HttpMessageHandler? handler = null)
    {
        _log = log;
        _state = state;

        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        })
        {
            Timeout = UpdateConfig.DownloadTimeout
        };

        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UpdateConfig.UserAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", UpdateConfig.GitHubApiVersion);
    }

#if DEBUG
    /// Debug-only simulation used by the test panel. Always Off in Release builds.
    public UpdateSimulation Simulation { get; set; } = UpdateSimulation.Off;
#endif

    public HttpClient HttpClient => _http;

    public async Task<UpdateCheckResult> CheckAsync(bool userRequested, CancellationToken cancellationToken = default)
    {
        var state = _state.Load();

        if (!userRequested && !_state.IsAutoCheckDue(state))
        {
            _log.Info("Automatic update check skipped: reusing the last GitHub result.");

            // Later is not a skip. If a newer release was already seen, keep showing it.
            if (state.LastKnownRelease is not null)
            {
                return Evaluate(state.LastKnownRelease, state);
            }

            return UpdateCheckResult.UpToDate();
        }

#if DEBUG
        if (Simulation != UpdateSimulation.Off)
        {
            return SimulateCheck(state);
        }
#endif

        if (!UpdateConfig.IsConfigured)
        {
            _log.Info("Update check skipped: no GitHub repository is configured.");
            return new UpdateCheckResult(UpdateCheckOutcome.Failed, null,
                "Updates are not configured for this build.", null);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, UpdateConfig.LatestReleaseUrl);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(UpdateConfig.RequestTimeout);

            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                && IsRateLimited(response, out var resetUtc))
            {
                _state.MarkRateLimited(resetUtc);
                _log.Warn($"GitHub rate limit reached. Not retrying until {resetUtc:u}.");
                return CachedOr(state, new UpdateCheckResult(UpdateCheckOutcome.RateLimited, null,
                    "GitHub is temporarily limiting update checks. Try again later.", resetUtc));
            }

            if (!response.IsSuccessStatusCode)
            {
                _log.Warn($"Update check returned HTTP {(int)response.StatusCode}.");
                return CachedOr(state, UpdateCheckResult.Failed("Unable to check for updates right now."));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            var release = ParseRelease(await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false));

            if (release is null)
            {
                return CachedOr(state, UpdateCheckResult.Failed("The latest release information could not be read."));
            }

            _state.MarkChecked(release.Version, release);
            return Evaluate(release, _state.Load());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn($"Update check failed: {ex.GetType().Name}: {ex.Message}");
            return CachedOr(state, UpdateCheckResult.Failed("Unable to check for updates right now."));
        }
    }

    private UpdateCheckResult CachedOr(UpdateState state, UpdateCheckResult fallback)
    {
        if (state.LastKnownRelease is not null)
        {
            _log.Info("GitHub was unreachable. Reusing the last known release.");
            return Evaluate(state.LastKnownRelease, state);
        }

        return fallback;
    }

    private UpdateCheckResult Evaluate(GitHubReleaseInfo release, UpdateState state)
    {
        if (!VersionUtil.IsNewer(release.Version, AppConstants.Version))
        {
            _log.Info($"Up to date. Installed {AppConstants.Version}, latest {release.Version}.");
            return new UpdateCheckResult(UpdateCheckOutcome.UpToDate, release, null, null);
        }

        if (release.Asset is null
            || !string.Equals(release.Asset.Name, UpdateConfig.ReleaseAssetName, StringComparison.OrdinalIgnoreCase)
            || !UpdateConfig.IsTrustedAssetUrl(release.Asset.DownloadUrl))
        {
            _log.Warn($"Release {release.TagName} has no trusted '{UpdateConfig.ReleaseAssetName}' asset.");
            return new UpdateCheckResult(UpdateCheckOutcome.MissingAsset, release,
                "The latest release does not contain an installer download.", null);
        }

        if (HashService.NormalizeDigest(release.Asset.Sha256) is null)
        {
            _log.Warn($"Release {release.TagName} has no SHA-256 digest and cannot be verified.");
            return new UpdateCheckResult(UpdateCheckOutcome.MissingAsset, release,
                "The latest release cannot be verified, so it is not offered as an update.", null);
        }

        if (VersionUtil.SameVersion(state.IgnoredVersion, release.Version))
        {
            _log.Info($"Update {release.Version} is available but was skipped by the user.");
            return new UpdateCheckResult(UpdateCheckOutcome.Skipped, release, null, null);
        }

        _log.Info($"Update available: {release.Version} (installed {AppConstants.Version}).");
        return new UpdateCheckResult(UpdateCheckOutcome.UpdateAvailable, release, null, null);
    }

    private GitHubReleaseInfo? ParseRelease(JsonDocument document)
    {
        var root = document.RootElement;

        // releases/latest never returns drafts or prereleases, but the flags are
        // checked anyway so a stable channel stays a stable channel.
        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        var tag = GetString(root, "tag_name");
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var version = VersionUtil.Normalize(tag);
        if (!VersionUtil.TryParse(version, out _))
        {
            _log.Warn($"Release tag '{tag}' is not a version number.");
            return null;
        }

        DateTimeOffset? published = null;
        if (root.TryGetProperty("published_at", out var publishedAt)
            && publishedAt.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(publishedAt.GetString(), out var parsedDate))
        {
            published = parsedDate;
        }

        return new GitHubReleaseInfo(
            tag!,
            version,
            GetString(root, "name") ?? $"{AppConstants.AppName} v{version}",
            SanitizeNotes(GetString(root, "body")),
            published,
            GetString(root, "html_url") ?? string.Empty,
            FindAsset(root));
    }

    /// Only the exact expected file name is ever considered, so source archives and
    /// unrelated attachments can never be launched.
    private static ReleaseAssetInfo? FindAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = GetString(asset, "name");

            if (!string.Equals(name, UpdateConfig.ReleaseAssetName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var url = GetString(asset, "browser_download_url");
            if (!UpdateConfig.IsTrustedAssetUrl(url))
            {
                continue;
            }

            long size = 0;
            if (asset.TryGetProperty("size", out var sizeElement) && sizeElement.ValueKind == JsonValueKind.Number)
            {
                size = sizeElement.GetInt64();
            }

            return new ReleaseAssetInfo(
                name!,
                url!,
                size,
                HashService.NormalizeDigest(GetString(asset, "digest")));
        }

        return null;
    }

    /// Release notes are rendered as plain text. Markdown decoration is stripped and
    /// no HTML from GitHub is ever interpreted by the UI.
    private static string SanitizeNotes(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "No release notes were provided.";
        }

        var lines = body.Replace("\r\n", "\n").Split('\n');
        var cleaned = new List<string>();

        foreach (var raw in lines)
        {
            var line = raw.Trim();

            if (line.Length == 0)
            {
                if (cleaned.Count > 0 && cleaned[^1].Length > 0)
                {
                    cleaned.Add(string.Empty);
                }

                continue;
            }

            line = line.TrimStart('#', '>', '*', '-', '+', ' ', '\t');
            line = line.Replace("**", string.Empty).Replace("__", string.Empty).Replace("`", string.Empty);

            if (line.Length > 0)
            {
                var bullet = raw.TrimStart().StartsWith('-') || raw.TrimStart().StartsWith('*');
                cleaned.Add(bullet ? "• " + line : line);
            }
        }

        var text = string.Join(Environment.NewLine, cleaned).Trim();
        if (text.Length == 0)
        {
            return "No release notes were provided.";
        }

        const int cardLimit = 2500;
        return text.Length <= cardLimit
            ? text
            : text[..cardLimit].TrimEnd() + Environment.NewLine + "…";
    }

    private static bool IsRateLimited(HttpResponseMessage response, out DateTimeOffset resetUtc)
    {
        resetUtc = DateTimeOffset.UtcNow.AddHours(1);

        var remaining = HeaderValue(response, "X-RateLimit-Remaining");
        var reset = HeaderValue(response, "X-RateLimit-Reset");

        if (long.TryParse(reset, out var epochSeconds))
        {
            resetUtc = DateTimeOffset.FromUnixTimeSeconds(epochSeconds);
        }

        return remaining is null || remaining == "0";
    }

    private static string? HeaderValue(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

#if DEBUG
    private UpdateCheckResult SimulateCheck(UpdateState state)
    {
        _log.Info($"Update check simulated: {Simulation}");

        var fakeVersion = "9.9.9";
        var asset = new ReleaseAssetInfo(
            UpdateConfig.ReleaseAssetName,
            "https://github.com/example/repo/releases/download/v9.9.9/BMTB_FiveM_DLSS5_Installer.exe",
            123456789,
            Simulation == UpdateSimulation.HashFailure
                ? new string('a', 64)
                : null);

        var release = new GitHubReleaseInfo(
            $"v{fakeVersion}",
            fakeVersion,
            $"{AppConstants.AppName} v{fakeVersion}",
            "• Simulated release notes for local testing." + Environment.NewLine + "• Nothing was downloaded.",
            DateTimeOffset.Now,
            "https://github.com/example/repo/releases/tag/v9.9.9",
            asset);

        return Simulation switch
        {
            UpdateSimulation.UpToDate => new UpdateCheckResult(UpdateCheckOutcome.UpToDate, null, null, null),
            UpdateSimulation.Offline => UpdateCheckResult.Failed("Unable to check for updates right now."),
            UpdateSimulation.RateLimited => new UpdateCheckResult(UpdateCheckOutcome.RateLimited, null,
                "GitHub is temporarily limiting update checks. Try again later.",
                DateTimeOffset.UtcNow.AddMinutes(30)),
            UpdateSimulation.MissingAsset => new UpdateCheckResult(UpdateCheckOutcome.MissingAsset,
                release with { Asset = null },
                "The latest release does not contain an installer download.", null),
            _ => VersionUtil.SameVersion(state.IgnoredVersion, fakeVersion)
                ? new UpdateCheckResult(UpdateCheckOutcome.Skipped, release, null, null)
                : new UpdateCheckResult(UpdateCheckOutcome.UpdateAvailable, release, null, null)
        };
    }
#endif
}
