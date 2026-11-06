using System.Diagnostics;
using System.Net.Http;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

public sealed record UpdateDownloadResult(bool Success, string? FilePath, string? Message);

/// Downloads a verified release asset and hands the swap over to the same
/// executable running in updater mode. Windows cannot overwrite a running EXE,
/// so the freshly downloaded copy performs the replacement.
public sealed class UpdateApplyService
{
    public const string ApplyUpdateSwitch = "--apply-update";

    private readonly LoggingService _log;
    private readonly GitHubUpdateService _github;
    private readonly UpdateVerificationService _verification;

    public UpdateApplyService(
        LoggingService log,
        GitHubUpdateService github,
        UpdateVerificationService verification)
    {
        _log = log;
        _github = github;
        _verification = verification;
    }

    public async Task<UpdateDownloadResult> DownloadAndVerifyAsync(
        GitHubReleaseInfo release,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (release.Asset is null)
        {
            return new UpdateDownloadResult(false, null,
                "The latest release does not contain an installer download.");
        }

#if DEBUG
        if (_github.Simulation == UpdateSimulation.HashFailure)
        {
            return new UpdateDownloadResult(false, null,
                "The downloaded update failed its integrity check. The update will not be installed.");
        }

        if (_github.Simulation != UpdateSimulation.Off)
        {
            return new UpdateDownloadResult(false, null,
                "Simulated updates are not downloaded. GitHub was not contacted.");
        }
#endif

        if (!UpdateConfig.IsTrustedAssetUrl(release.Asset.DownloadUrl))
        {
            _log.Warn("Update download rejected: the URL is not a release download from the BMTB repository.");
            return new UpdateDownloadResult(false, null,
                "The update download is not from GitHub and will not be installed.");
        }

        if (!string.Equals(release.Asset.Name, UpdateConfig.ReleaseAssetName, StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateDownloadResult(false, null,
                "The latest release does not contain an installer download.");
        }

        if (HashService.NormalizeDigest(release.Asset.Sha256) is null)
        {
            _log.Warn($"Update {release.Version} rejected before download: GitHub reported no SHA-256 digest.");
            return new UpdateDownloadResult(false, null, UpdateVerificationService.NoDigestMessage);
        }

        var stagingDirectory = Path.Combine(AppPaths.UpdatesRoot, "v" + release.Version);
        var destination = Path.Combine(stagingDirectory, UpdateConfig.ReleaseAssetName);
        var temporary = destination + ".part";

        try
        {
            CleanupOldDownloads(keepVersion: release.Version);
            Directory.CreateDirectory(stagingDirectory);

            _log.Info($"Downloading update {release.Version} from GitHub.");

            using var response = await _github.HttpClient
                .GetAsync(release.Asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!UpdateConfig.IsTrustedDownloadHost(response.RequestMessage?.RequestUri))
            {
                _log.Warn($"Update download rejected: redirected to {response.RequestMessage?.RequestUri?.Host}.");
                return new UpdateDownloadResult(false, null,
                    "The update download is not from GitHub and will not be installed.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateDownloadResult(false, null,
                    "The update could not be downloaded right now.");
            }

            var total = response.Content.Headers.ContentLength
                        ?? (release.Asset.Size > 0 ? release.Asset.Size : null);

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken)
                             .ConfigureAwait(false))
            await using (var target = new FileStream(
                             temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                             1024 * 128, useAsync: true))
            {
                var buffer = new byte[1024 * 128];
                long received = 0;
                var started = Stopwatch.StartNew();
                var lastReport = TimeSpan.Zero;

                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;

                    // Report roughly 10 times a second: real byte counts, no fake progress.
                    if (started.Elapsed - lastReport > TimeSpan.FromMilliseconds(100))
                    {
                        lastReport = started.Elapsed;
                        var speed = received / Math.Max(0.001, started.Elapsed.TotalSeconds);
                        progress?.Report(new DownloadProgress(received, total, speed));
                    }
                }

                progress?.Report(new DownloadProgress(received, total ?? received,
                    received / Math.Max(0.001, started.Elapsed.TotalSeconds)));
            }

            File.Move(temporary, destination, overwrite: true);

            var verification = await _verification
                .VerifyAsync(destination, release.Asset.Sha256, cancellationToken)
                .ConfigureAwait(false);

            if (!verification.Success)
            {
                TryDelete(destination);
                return new UpdateDownloadResult(false, null, verification.Message);
            }

            _log.Info($"Update {release.Version} downloaded and verified.");
            return new UpdateDownloadResult(true, destination, null);
        }
        catch (OperationCanceledException)
        {
            TryDelete(temporary);
            TryDelete(destination);
            throw;
        }
        catch (Exception ex)
        {
            _log.Error("Update download failed.", ex);
            TryDelete(temporary);
            TryDelete(destination);
            return new UpdateDownloadResult(false, null, "The update could not be downloaded.");
        }
    }

    /// Starts the verified download in updater mode, then the caller exits so the
    /// running EXE can be replaced.
    public bool LaunchUpdater(string verifiedUpdatePath)
    {
        try
        {
            var target = AppPaths.CurrentExecutablePath;

            if (PathSafety.SamePath(verifiedUpdatePath, target))
            {
                _log.Warn("Update launch skipped: the downloaded file is the running executable.");
                return false;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = verifiedUpdatePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(verifiedUpdatePath) ?? AppContext.BaseDirectory
            };

            startInfo.ArgumentList.Add(ApplyUpdateSwitch);
            startInfo.ArgumentList.Add("--pid");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
            startInfo.ArgumentList.Add("--target");
            startInfo.ArgumentList.Add(target);

            var process = Process.Start(startInfo);

            if (process is null)
            {
                _log.Error("Update helper could not be started.");
                return false;
            }

            _log.Info($"Update helper started (pid {process.Id}). Replacing {target}.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Update helper could not be started.", ex);
            return false;
        }
    }

    public void CleanupOldDownloads(string? keepVersion = null)
    {
        try
        {
            if (!Directory.Exists(AppPaths.UpdatesRoot))
            {
                return;
            }

            foreach (var directory in Directory.EnumerateDirectories(AppPaths.UpdatesRoot))
            {
                var name = Path.GetFileName(directory);

                if (keepVersion is not null
                    && string.Equals(name, "v" + keepVersion, StringComparison.OrdinalIgnoreCase))
                {
                    // Remove a stale partial download but keep the folder.
                    foreach (var partial in Directory.EnumerateFiles(directory, "*.part"))
                    {
                        TryDelete(partial);
                    }

                    continue;
                }

                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Old update downloads could not be cleaned up: {ex.Message}");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Leftover staging files are harmless.
        }
    }
}
