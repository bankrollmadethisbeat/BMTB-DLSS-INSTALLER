using System.Text.Json;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Puts FiveM back the way it was before BMTB ever ran. Only files listed in the
/// original backup manifest are touched; the plugins and reshade-shaders folders
/// themselves are never deleted.
public sealed class RestoreService
{
    private readonly LoggingService _log;
    private readonly BackupService _backup;
    private readonly ProcessDetectionService _processes;
    private readonly FiveMDetectionService _detection;
    private readonly PayloadService _payload;
    private readonly HashService _hash;

    public RestoreService(
        LoggingService log,
        BackupService backup,
        ProcessDetectionService processes,
        FiveMDetectionService detection,
        PayloadService payload,
        HashService hash)
    {
        _log = log;
        _backup = backup;
        _processes = processes;
        _detection = detection;
        _payload = payload;
        _hash = hash;
    }

    public bool CanRestore(FiveMLocation location) =>
        location.IsValid && _backup.HasOriginalBackup(location);

    public async Task<InstallResult> RestoreOriginalFilesAsync(
        FiveMLocation location,
        IProgress<RestoreProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // Restore is not package specific; the value only rides along in the result.
        const DlssPackageType package = DlssPackageType.Rtx50;

        try
        {
            if (!location.IsValid)
            {
                return new InstallResult(false, InstallOperation.Restore, package,
                    "Game installation could not be verified.", null, false);
            }

            if (_processes.IsGameRunning(location, out var runningProcess))
            {
                return new InstallResult(false, InstallOperation.Restore, package,
                    $"{location.ProductLabel} is currently running. Please close {location.ProductLabel} before restoring files.",
                    $"Running process: {runningProcess}", false);
            }

            if (!_detection.HasWriteAccess(location, out var accessMessage))
            {
                return new InstallResult(false, InstallOperation.Restore, package,
                    "Unable to access selected folder.", accessMessage, false);
            }

            try
            {
                _backup.EnsureNoLinks(location);
            }
            catch (IOException ex)
            {
                return new InstallResult(false, InstallOperation.Restore, package,
                    "The game folder contains a link to another location, so nothing was changed.",
                    ex.Message, false);
            }

            try
            {
                await _backup.RecoverInterruptedSessionAsync(location, cancellationToken).ConfigureAwait(false);
            }
            catch (BackupMigrationException ex)
            {
                return new InstallResult(false, InstallOperation.Restore, package,
                    "Your existing BMTB backup could not be moved to its new location, so nothing was changed.",
                    ex.ToString(), false);
            }

            var directory = _backup.OriginalBackupDirectory(location);
            var manifest = await _backup.LoadOriginalBackupAsync(location, cancellationToken).ConfigureAwait(false);

            if (manifest is null)
            {
                return new InstallResult(false, InstallOperation.Restore, package,
                    "No BMTB backup was found for this game installation.", null, false);
            }

            var installManifest = ReadInstallManifest(location);
            var installedPackage = await ResolveInstalledPackageAsync(
                    location,
                    installManifest,
                    cancellationToken)
                .ConfigureAwait(false);
            var payloadHashCandidates = BuildPayloadHashCandidates();
            var payloadHashes = BuildPayloadHashLookup(installedPackage);

            // Everything this restore may change, so a failure part-way can be undone.
            var sessionPaths = manifest.Files.Select(f => f.RelativePath)
                .Concat(payloadHashCandidates.Keys)
                .Concat(installManifest?.Files.Select(f => f.RelativePath) ?? Enumerable.Empty<string>())
                .Append(AppConstants.InstallManifestFileName)
                .Where(PathSafety.IsSafeRelativePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            await _backup.CreateBackupAsync(
                    location, sessionPaths, BackupKind.Session, cancellationToken,
                    Phase(progress, RestoreStage.Snapshot, 0, 45))
                .ConfigureAwait(false);

            _log.Info("Restore starting from the original pre-BMTB backup.");

            try
            {
                var changed = await _backup.RestoreAsync(
                        location,
                        directory,
                        manifest,
                        payloadHashCandidates,
                        treatPayloadBackedUpFilesAsInstallerOwned: true,
                        cancellationToken,
                        Phase(progress, RestoreStage.Originals, 45, 80))
                    .ConfigureAwait(false);

                changed += await RemoveRemainingPayloadFilesAsync(
                        location,
                        installManifest,
                        payloadHashes,
                        Phase(progress, RestoreStage.Cleanup, 80, 98),
                        cancellationToken)
                    .ConfigureAwait(false);

                RemoveInstallManifest(location);
                _backup.CompleteSession(location);
                progress?.Report(new RestoreProgress(RestoreStage.Finish, 100));

                _log.Info($"Previous {location.ProductLabel} files restored successfully ({changed} change(s)).");
            }
            catch (Exception ex)
            {
                _log.Error("Restore failed part-way. Rolling back.", ex);
                var rolledBack = await TryRollbackAsync(location).ConfigureAwait(false);

                return new InstallResult(false, InstallOperation.Restore, package,
                    rolledBack
                        ? "Restore failed. Your files were put back to how they were before the restore."
                        : "Your previous files could not be fully restored.",
                    ex.ToString(), rolledBack);
            }

            return new InstallResult(true, InstallOperation.Restore, package,
                $"Previous {location.ProductLabel} files restored successfully.", null, false);
        }
        catch (Exception ex)
        {
            _log.Error("Restore failed.", ex);
            return new InstallResult(false, InstallOperation.Restore, package,
                "Your previous files could not be fully restored.", ex.ToString(), false);
        }
    }

    /// Maps a 0-1 fraction from one restore phase onto its slice of the overall bar.
    private static IProgress<double>? Phase(
        IProgress<RestoreProgress>? progress, RestoreStage stage, double from, double to)
    {
        if (progress is null)
        {
            return null;
        }

        progress.Report(new RestoreProgress(stage, from));
        return new PhaseProgress(fraction =>
            progress.Report(new RestoreProgress(stage, from + (to - from) * Math.Clamp(fraction, 0, 1))));
    }

    private sealed class PhaseProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private async Task<bool> TryRollbackAsync(FiveMLocation location)
    {
        try
        {
            var sessionDirectory = _backup.SessionBackupDirectory(location);
            var snapshot = _backup.LoadManifest(sessionDirectory);

            if (snapshot is null)
            {
                _log.Error("Restore rollback snapshot was unavailable; the plugins folder was left as-is.");
                return false;
            }

            await _backup.RestoreAsync(location, sessionDirectory, snapshot).ConfigureAwait(false);
            _backup.CleanupTemporaryFiles(location.PluginsPath);
            _backup.DeleteSessionBackup(location);
            _log.Info("Restore rollback complete.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Restore rollback failed.", ex);
            return false;
        }
    }

    private async Task<DlssPackageType> ResolveInstalledPackageAsync(
        FiveMLocation location,
        InstallManifest? installManifest,
        CancellationToken cancellationToken)
    {
        if (installManifest is not null)
        {
            return installManifest.PackageType;
        }

        var gpuFile = Path.Combine(location.PluginsPath, PayloadService.GpuSpecificFileName);

        if (File.Exists(gpuFile))
        {
            var onDisk = await _hash.ComputeFileHashAsync(gpuFile, null, cancellationToken).ConfigureAwait(false);
            return _payload.IdentifyPackageFromGpuFileHash(onDisk) ?? DlssPackageType.Rtx50;
        }

        return DlssPackageType.Rtx50;
    }

    private IReadOnlyDictionary<string, IReadOnlyList<string>> BuildPayloadHashCandidates()
    {
        var lookup = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var package in new[] { DlssPackageType.Rtx50, DlssPackageType.Rtx20_30_40 })
        {
            foreach (var entry in _payload.GetEntries(package))
            {
                if (!lookup.TryGetValue(entry.RelativePath, out var hashes))
                {
                    hashes = new List<string>();
                    lookup[entry.RelativePath] = hashes;
                }

                if (!hashes.Any(hash => HashService.HashesMatch(hash, entry.Sha256)))
                {
                    hashes.Add(entry.Sha256);
                }
            }
        }

        return lookup.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    private IReadOnlyDictionary<string, string> BuildPayloadHashLookup(DlssPackageType package) =>
        _payload.GetEntries(package)
            .ToDictionary(entry => entry.RelativePath, entry => entry.Sha256, StringComparer.OrdinalIgnoreCase);

    private async Task<int> RemoveRemainingPayloadFilesAsync(
        FiveMLocation location,
        InstallManifest? installManifest,
        IReadOnlyDictionary<string, string> payloadHashes,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (installManifest is not null)
        {
            foreach (var file in installManifest.Files)
            {
                paths.Add(file.RelativePath);
            }
        }
        else
        {
            foreach (var relativePath in payloadHashes.Keys)
            {
                paths.Add(relativePath);
            }
        }

        var removed = 0;
        var checkedCount = 0;

        foreach (var relativePath in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(checkedCount++ / (double)Math.Max(1, paths.Count));

            if (!payloadHashes.TryGetValue(relativePath, out var expectedHash))
            {
                continue;
            }

            if (!PathSafety.TryResolveUnderRoot(location.PluginsPath, relativePath, out var target)
                || !File.Exists(target))
            {
                continue;
            }

            var onDisk = await _hash.ComputeFileHashAsync(target, null, cancellationToken).ConfigureAwait(false);

            if (!HashService.HashesMatch(onDisk, expectedHash))
            {
                continue;
            }

            File.Delete(target);
            removed++;
            _log.Info($"Removed remaining installer-owned file: {relativePath}");
        }

        return removed;
    }

    private InstallManifest? ReadInstallManifest(FiveMLocation location)
    {
        var path = Path.Combine(location.PluginsPath, AppConstants.InstallManifestFileName);

        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<InstallManifest>(stream);
        }
        catch (Exception ex)
        {
            _log.Warn($"Installation fingerprint could not be read before restore: {ex.Message}");
            return null;
        }
    }

    private void RemoveInstallManifest(FiveMLocation location)
    {
        var path = Path.Combine(location.PluginsPath, AppConstants.InstallManifestFileName);

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                _log.Info("Installation fingerprint removed.");
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not remove the installation fingerprint: {ex.Message}");
        }
    }
}
