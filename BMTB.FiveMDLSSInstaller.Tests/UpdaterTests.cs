using System.Net.Http;
using BMTB.FiveMDLSSInstaller;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

public class UpdaterTests : IDisposable
{
    private static readonly string RepoDownload =
        $"https://github.com/{UpdateConfig.GitHubOwner}/{UpdateConfig.GitHubRepository}/releases/download";

    private static readonly string SampleDigest = "sha256:" + new string('b', 64);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"bmtb-updater-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }

    private UpdateStateStore NewStore(LoggingService log) =>
        new(log, Path.Combine(_root, "update-state.json"));

    private static GitHubUpdateService Offline(LoggingService log, UpdateStateStore store) =>
        new(log, store, new OfflineHandler());

    private static GitHubReleaseInfo Release(string version, string? url = null, string? digest = "default") =>
        new(
            "v" + version,
            version,
            $"BMTB FiveM DLSS 5 v{version}",
            "Notes",
            DateTimeOffset.UtcNow,
            $"https://github.com/{UpdateConfig.GitHubOwner}/{UpdateConfig.GitHubRepository}/releases/tag/v{version}",
            new ReleaseAssetInfo(
                UpdateConfig.ReleaseAssetName,
                url ?? $"{RepoDownload}/v{version}/{UpdateConfig.ReleaseAssetName}",
                1024,
                digest == "default" ? SampleDigest : digest));

    [Fact]
    public async Task AnUnreachableGitHubNeverBreaksTheInstaller()
    {
        var log = new LoggingService();
        var service = Offline(log, NewStore(log));

        var result = await service.CheckAsync(userRequested: true);

        Assert.NotEqual(UpdateCheckOutcome.UpdateAvailable, result.Outcome);
        Assert.False(result.HasUpdate);
    }

    [Fact]
    public async Task AnUntrustedDownloadUrlIsNeverFetched()
    {
        var log = new LoggingService();
        var github = Offline(log, NewStore(log));
        var apply = new UpdateApplyService(log, github, new UpdateVerificationService(log, new HashService()));

        var release = Release("1.1.0", "https://example.invalid/BMTB_FiveM_DLSS5_Installer.exe");

        var result = await apply.DownloadAndVerifyAsync(release);

        Assert.False(result.Success);
        Assert.Null(result.FilePath);
        Assert.Contains("GitHub", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AReleaseWithoutADigestIsNeverDownloaded()
    {
        var log = new LoggingService();
        var github = Offline(log, NewStore(log));
        var apply = new UpdateApplyService(log, github, new UpdateVerificationService(log, new HashService()));

        var result = await apply.DownloadAndVerifyAsync(Release("1.1.0", digest: null));

        Assert.False(result.Success);
        Assert.Equal(UpdateVerificationService.NoDigestMessage, result.Message);
    }

    [Fact]
    public void OnlyThisRepositorysReleaseDownloadsAreTrusted()
    {
        Assert.True(UpdateConfig.IsTrustedAssetUrl($"{RepoDownload}/v1.1.0/BMTB_FiveM_DLSS5_Installer.exe"));

        Assert.False(UpdateConfig.IsTrustedAssetUrl(
            "https://github.com/someone-else/repo/releases/download/v1.1.0/BMTB_FiveM_DLSS5_Installer.exe"));
        Assert.False(UpdateConfig.IsTrustedAssetUrl(
            $"https://github.com/{UpdateConfig.GitHubOwner}/{UpdateConfig.GitHubRepository}/raw/main/x.exe"));
        Assert.False(UpdateConfig.IsTrustedAssetUrl(
            "https://objects.githubusercontent.com/github-production-release-asset/123/file"));
        Assert.False(UpdateConfig.IsTrustedAssetUrl($"http://github.com/{UpdateConfig.GitHubOwner}/x.exe"));
        Assert.False(UpdateConfig.IsTrustedAssetUrl(
            $"https://github.com:8443/{UpdateConfig.GitHubOwner}/{UpdateConfig.GitHubRepository}/releases/download/v1/x.exe"));
        Assert.False(UpdateConfig.IsTrustedAssetUrl("https://example.invalid/BMTB_FiveM_DLSS5_Installer.exe"));
        Assert.False(UpdateConfig.IsTrustedAssetUrl("https://evil.example/github.com/file.exe"));
        Assert.False(UpdateConfig.IsTrustedAssetUrl(null));
    }

    [Fact]
    public void RedirectsMustStayOnGitHubAssetHosts()
    {
        Assert.True(UpdateConfig.IsTrustedDownloadHost(new Uri("https://release-assets.githubusercontent.com/a/b")));
        Assert.True(UpdateConfig.IsTrustedDownloadHost(new Uri("https://objects.githubusercontent.com/a/b")));
        Assert.True(UpdateConfig.IsTrustedDownloadHost(new Uri($"{RepoDownload}/v1/x.exe")));

        Assert.False(UpdateConfig.IsTrustedDownloadHost(new Uri("https://raw.githubusercontent.com/a/b/c.exe")));
        Assert.False(UpdateConfig.IsTrustedDownloadHost(new Uri("https://gist.github.com/a")));
        Assert.False(UpdateConfig.IsTrustedDownloadHost(new Uri("http://objects.githubusercontent.com/a")));
        Assert.False(UpdateConfig.IsTrustedDownloadHost(null));
    }

    [Fact]
    public async Task SkippingOneVersionStillShowsTheNextRelease()
    {
        var log = new LoggingService();
        var store = NewStore(log);

        store.SkipVersion("1.1.0");

        var next = Release("1.2.0");
        store.MarkChecked(next.Version, next);

        var result = await Offline(log, store).CheckAsync(userRequested: false);

        Assert.Equal(UpdateCheckOutcome.UpdateAvailable, result.Outcome);
        Assert.Equal("1.2.0", result.Release?.Version);
    }

    [Fact]
    public async Task ASkippedVersionStaysQuietUntilANewerOneAppears()
    {
        var log = new LoggingService();
        var store = NewStore(log);

        var release = Release("1.1.0");
        store.MarkChecked(release.Version, release);
        store.SkipVersion("1.1.0");

        var result = await Offline(log, store).CheckAsync(userRequested: false);

        Assert.Equal(UpdateCheckOutcome.Skipped, result.Outcome);
        Assert.False(result.HasUpdate);
    }

    [Fact]
    public void UpdatesAreOffUntilOwnerAndRepositoryAreFilledIn()
    {
        var configured = UpdateConfig.IsConfigured;

        Assert.Equal(
            !UpdateConfig.GitHubOwner.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase)
            && !UpdateConfig.GitHubRepository.StartsWith("YOUR_", StringComparison.OrdinalIgnoreCase),
            configured);

        Assert.Equal("BMTB_FiveM_DLSS5_Installer.exe", UpdateConfig.ReleaseAssetName);
        Assert.Equal("Stable", UpdateConfig.UpdateChannel);
    }

    [Theory]
    [InlineData("sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
        "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData("E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855",
        "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855")]
    public void GitHubDigestsAreAccepted(string digest, string expected)
    {
        Assert.Equal(expected, HashService.NormalizeDigest(digest));
    }

    [Theory]
    [InlineData("md5:abc")]
    [InlineData("sha256:tooshort")]
    [InlineData("")]
    [InlineData(null)]
    public void UnusableDigestsAreRejected(string? digest)
    {
        Assert.Null(HashService.NormalizeDigest(digest));
    }

    [Fact]
    public async Task AHashMismatchOrMissingDigestStopsTheUpdate()
    {
        var log = new LoggingService();
        var verification = new UpdateVerificationService(log, new HashService());

        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "update.bin");
        await File.WriteAllTextAsync(file, "pretend installer");

        var bad = await verification.VerifyAsync(file, "sha256:" + new string('a', 64));
        Assert.False(bad.Success);
        Assert.Contains("integrity", bad.Message, StringComparison.OrdinalIgnoreCase);

        var hash = await new HashService().ComputeFileHashAsync(file);
        var good = await verification.VerifyAsync(file, hash);
        Assert.True(good.Success);

        var noDigest = await verification.VerifyAsync(file, null);
        Assert.False(noDigest.Success);
        Assert.Equal(UpdateVerificationService.NoDigestMessage, noDigest.Message);
    }

    [Fact]
    public async Task AnUnsignedUpdateIsRejectedWhenSignaturesAreRequired()
    {
        var log = new LoggingService();
        var verification = new UpdateVerificationService(log, new HashService())
        {
            RequireAuthenticodeSignature = true,
            ExpectedPublisher = "CN=BMTB"
        };

        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "unsigned.exe");
        await File.WriteAllTextAsync(file, "not a signed binary");
        var hash = await new HashService().ComputeFileHashAsync(file);

        var result = await verification.VerifyAsync(file, hash);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task AMissingDownloadIsReportedRatherThanLaunched()
    {
        var log = new LoggingService();
        var verification = new UpdateVerificationService(log, new HashService());

        var result = await verification.VerifyAsync(Path.Combine(_root, "missing.exe"), SampleDigest);

        Assert.False(result.Success);
    }

    [Fact]
    public void UpdaterArgumentsAreParsedOnlyWhenComplete()
    {
        var request = UpdaterMode.TryParse(new[]
        {
            "--apply-update", "--pid", "4242", "--target", @"C:\Apps\BMTB_FiveM_DLSS5_Installer.exe"
        });

        Assert.NotNull(request);
        Assert.Equal(4242, request!.ProcessId);
        Assert.Equal(@"C:\Apps\BMTB_FiveM_DLSS5_Installer.exe", request.TargetPath);

        Assert.Null(UpdaterMode.TryParse(Array.Empty<string>()));
        Assert.Null(UpdaterMode.TryParse(new[] { "--apply-update" }));
        Assert.Null(UpdaterMode.TryParse(new[] { "--pid", "1", "--target", "x.exe" }));
    }

    [Fact]
    public void UpdaterModeOnlyReplacesAnotherCopyOfThisInstaller()
    {
        var installerBinary = typeof(UpdaterMode).Assembly.Location;
        var foreignBinary = typeof(Assert).Assembly.Location;

        var updatesRoot = Path.Combine(_root, "Updates");
        var source = Path.Combine(updatesRoot, "v9.9.9", UpdateConfig.ReleaseAssetName);
        var appFolder = Path.Combine(_root, "App");
        var target = Path.Combine(appFolder, "BMTB Installer (1).exe");
        var foreign = Path.Combine(appFolder, "Other.exe");

        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        Directory.CreateDirectory(appFolder);
        File.Copy(installerBinary, source);
        File.Copy(installerBinary, target);
        File.Copy(foreignBinary, foreign);

        Assert.Null(UpdaterMode.Validate(new UpdaterMode.Request(4242, target), source, updatesRoot));

        Assert.NotNull(UpdaterMode.Validate(new UpdaterMode.Request(4242, foreign), source, updatesRoot));
        Assert.NotNull(UpdaterMode.Validate(new UpdaterMode.Request(0, target), source, updatesRoot));
        Assert.NotNull(UpdaterMode.Validate(new UpdaterMode.Request(4242, "relative.exe"), source, updatesRoot));
        Assert.NotNull(UpdaterMode.Validate(
            new UpdaterMode.Request(4242, Path.Combine(appFolder, "missing.exe")), source, updatesRoot));
        Assert.NotNull(UpdaterMode.Validate(
            new UpdaterMode.Request(4242, Path.ChangeExtension(target, ".dll")), source, updatesRoot));

        // The helper must itself be a staged download, not a copy started from anywhere.
        Assert.NotNull(UpdaterMode.Validate(new UpdaterMode.Request(4242, foreign), target, updatesRoot));
        Assert.NotNull(UpdaterMode.Validate(new UpdaterMode.Request(4242, source), source, updatesRoot));
    }

    /// A staged "new" build and an installed "old" build. Both are the real installer
    /// binary, so the identity check passes; bytes appended after the PE image make
    /// them distinguishable without touching the version resource.
    private (string UpdatesRoot, string Source, string Target) StageSwap()
    {
        var binary = File.ReadAllBytes(typeof(UpdaterMode).Assembly.Location);
        var updatesRoot = Path.Combine(_root, "Updates");
        var source = Path.Combine(updatesRoot, "v9.9.9", UpdateConfig.ReleaseAssetName);
        var target = Path.Combine(_root, "App", UpdateConfig.ReleaseAssetName);

        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(source, binary.Concat("NEW BUILD"u8.ToArray()).ToArray());
        File.WriteAllBytes(target, binary.Concat("OLD BUILD"u8.ToArray()).ToArray());

        return (updatesRoot, source, target);
    }

    private static bool EndsWith(string path, string marker) =>
        File.ReadAllBytes(path).AsSpan().EndsWith(System.Text.Encoding.ASCII.GetBytes(marker));

    // A PID that is not running: the previous version has already exited.
    private const int ExitedProcessId = 0x7FFFFFF0;

    [Fact]
    public void TheUpdaterSwapsTheExeAndRelaunchesIt()
    {
        var (updatesRoot, source, target) = StageSwap();
        var started = new List<string>();

        var outcome = UpdaterMode.Apply(
            new UpdaterMode.Request(ExitedProcessId, target), source, updatesRoot, new LoggingService(),
            (from, to) => File.Copy(from, to, overwrite: true), started.Add);

        Assert.Equal(UpdaterMode.Outcome.Replaced, outcome);
        Assert.True(EndsWith(target, "NEW BUILD"));
        Assert.False(File.Exists(target + ".old"));
        Assert.Equal(new[] { target }, started);
    }

    [Fact]
    public void AFailedSwapPutsThePreviousExeBackAndRelaunchesIt()
    {
        var (updatesRoot, source, target) = StageSwap();
        var started = new List<string>();

        var outcome = UpdaterMode.Apply(
            new UpdaterMode.Request(ExitedProcessId, target), source, updatesRoot, new LoggingService(),
            (_, to) =>
            {
                File.WriteAllText(to, "half written");
                throw new IOException("Simulated lock on the target.");
            },
            started.Add);

        Assert.Equal(UpdaterMode.Outcome.RolledBack, outcome);
        Assert.True(EndsWith(target, "OLD BUILD"));
        Assert.False(File.Exists(target + ".old"));
        Assert.Equal(new[] { target }, started);
    }

    [Fact]
    public void TheUpdaterRefusesWhenThePidBelongsToAnotherProgram()
    {
        var (updatesRoot, source, target) = StageSwap();
        var started = new List<string>();

        // The test host is alive and is not the installer being replaced.
        var outcome = UpdaterMode.Apply(
            new UpdaterMode.Request(Environment.ProcessId, target), source, updatesRoot, new LoggingService(),
            (from, to) => File.Copy(from, to, overwrite: true), started.Add);

        Assert.Equal(UpdaterMode.Outcome.Refused, outcome);
        Assert.True(EndsWith(target, "OLD BUILD"));
        Assert.Empty(started);
    }

    [Fact]
    public void SkippingAVersionIsRememberedAndClearable()
    {
        var log = new LoggingService();
        var store = NewStore(log);

        store.SkipVersion("v1.4.0");
        Assert.Equal("1.4.0", store.Load().IgnoredVersion);

        var state = store.Load();
        state.IgnoredVersion = null;
        store.Save(state);
        Assert.Null(store.Load().IgnoredVersion);
    }

    [Fact]
    public async Task CachedUpdateIsSurfacedOnTheNextLaunchWithoutGitHub()
    {
        var log = new LoggingService();
        var store = NewStore(log);

        var release = Release("1.10.0");
        store.MarkChecked(release.Version, release);

        var result = await Offline(log, store).CheckAsync(userRequested: false);

        Assert.Equal(UpdateCheckOutcome.UpdateAvailable, result.Outcome);
        Assert.True(result.HasUpdate);
        Assert.Equal("1.10.0", result.Release?.Version);
    }

    [Theory]
    [InlineData("https://example.invalid/BMTB_FiveM_DLSS5_Installer.exe", "default")]
    [InlineData("https://github.com/someone-else/repo/releases/download/v1.10.0/BMTB_FiveM_DLSS5_Installer.exe", "default")]
    [InlineData(null, null)]
    public async Task ACachedUntrustedOrUnverifiableAssetIsNotOfferedAsAnUpdate(string? url, string? digest)
    {
        var log = new LoggingService();
        var store = NewStore(log);

        var release = Release("1.10.0", url, digest);
        store.MarkChecked(release.Version, release);

        var result = await Offline(log, store).CheckAsync(userRequested: false);

        Assert.Equal(UpdateCheckOutcome.MissingAsset, result.Outcome);
        Assert.False(result.HasUpdate);
    }

    [Fact]
    public void AutomaticChecksAreThrottledButManualChecksAreNot()
    {
        var log = new LoggingService();
        var store = NewStore(log);

        var justChecked = new UpdateState { LastCheckedUtc = DateTimeOffset.UtcNow };
        Assert.False(store.IsAutoCheckDue(justChecked));

        var stale = new UpdateState
        {
            LastCheckedUtc = DateTimeOffset.UtcNow - UpdateConfig.AutoCheckInterval - TimeSpan.FromMinutes(1)
        };
        Assert.True(store.IsAutoCheckDue(stale));

        // A live rate limit suppresses automatic checks until it resets.
        var limited = new UpdateState
        {
            LastCheckedUtc = null,
            RateLimitResetUtc = DateTimeOffset.UtcNow.AddMinutes(20)
        };
        Assert.False(store.IsAutoCheckDue(limited));
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Tests never contact GitHub.");
    }
}
