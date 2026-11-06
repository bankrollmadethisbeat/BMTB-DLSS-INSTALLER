using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Installs the embedded payload as a transaction:
/// validate -> original backup -> rollback snapshot -> atomic copy -> verify -> fingerprint.
/// Any failure after files start changing rolls the plugins folder back.
public sealed class InstallerService
{
    private const string TempSuffix = BackupService.TempSuffix;

    private const double ValidateEnd = 5;
    private const double BackupEnd = 20;
    private const double CopyEnd = 75;
    private const double VerifyEnd = 95;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly LoggingService _log;
    private readonly PayloadService _payload;
    private readonly BackupService _backup;
    private readonly HashService _hash;
    private readonly FiveMDetectionService _detection;
    private readonly ProcessDetectionService _processes;

    public InstallerService(
        LoggingService log,
        PayloadService payload,
        BackupService backup,
        HashService hash,
        FiveMDetectionService detection,
        ProcessDetectionService processes)
    {
        _log = log;
        _payload = payload;
        _backup = backup;
        _hash = hash;
        _detection = detection;
        _processes = processes;
    }

    /// Failure injection used by the rollback tests and the Debug test panel.
    /// Internal, so no Release UI or external caller can reach it.
    internal int? DebugFailAfterFileCount { get; set; }

    /// Non-FiveM game folders are an experimental Debug-build feature only.
    internal bool AllowGenericGames { get; set; } =
#if DEBUG
        true;
#else
        false;
#endif

    public async Task<InstallResult> InstallAsync(
        FiveMLocation location,
        DlssPackageType package,
        InstallOperation operation,
        IProgress<InstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var filesTouched = false;

        try
        {
            _log.Info($"{operation} starting: package {package.FolderName()} -> {location.PluginsPath}");

            // ---- Validate -------------------------------------------------
            progress?.Report(new InstallProgress(InstallStage.Validate, 1));

            location = _detection.Validate(location.AppPath, location.Source);
            if (!location.IsValid)
            {
                return Fail(operation, package,
                    "Game installation could not be verified.",
                    location.ValidationMessage, rolledBack: false);
            }

            if (_processes.IsGameRunning(location, out var runningProcess))
            {
                return Fail(operation, package,
                    $"{location.ProductLabel} is currently running. Please close {location.ProductLabel} before installing DLSS files.",
                    $"Running process: {runningProcess}", rolledBack: false);
            }

            if (location.IsGenericGame && !AllowGenericGames)
            {
                return Fail(operation, package,
                    "Select your FiveM.app folder.",
                    $"'{location.AppPath}' is not a FiveM installation.", rolledBack: false);
            }

            if (!_payload.IsAvailable)
            {
                return Fail(operation, package,
                    "The installer payload is missing from this build.",
                    "No embedded payload manifest was found.", rolledBack: false);
            }

            var entries = _payload.GetEntries(package);
            var controlled = entries.Select(e => e.RelativePath).ToArray();
            var payloadPaths = controlled.Concat(_payload.Directories);

            // Session snapshot also covers the fingerprint so a failed repair
            // rolls back to "installed", not to "files present, marker gone".
            var sessionPaths = controlled
                .Append(AppConstants.InstallManifestFileName)
                .ToArray();

            if (payloadPaths.FirstOrDefault(path => !PathSafety.IsSafeRelativePath(path)) is { } unsafePath)
            {
                return Fail(operation, package,
                    "The installer payload is invalid.",
                    $"Refusing unsafe payload path '{unsafePath}'.",
                    rolledBack: false);
            }

            try
            {
                _backup.EnsureNoLinks(location, payloadPaths
                    .Select(path => PathSafety.ResolveUnderRoot(location.PluginsPath, path))
                    .ToArray());
            }
            catch (IOException ex)
            {
                return Fail(operation, package,
                    "The game folder contains a link to another location, so nothing was changed.",
                    ex.Message, rolledBack: false);
            }

            Directory.CreateDirectory(location.PluginsPath);

            if (!_detection.HasWriteAccess(location, out var accessMessage))
            {
                return Fail(operation, package, "Unable to access selected folder.", accessMessage, false);
            }

            var requiredBytes = RequiredFreeSpace(entries);
            if (AvailableFreeSpace(location.AppPath) is { } freeBytes && freeBytes < requiredBytes)
            {
                return Fail(operation, package,
                    $"Not enough free disk space. About {requiredBytes / (1024 * 1024):N0} MB is needed.",
                    $"{freeBytes:N0} bytes free on the drive holding '{location.AppPath}'.", rolledBack: false);
            }

            if (await _backup.RecoverInterruptedSessionAsync(location, cancellationToken).ConfigureAwait(false))
            {
                _log.Info("A previously interrupted operation was rolled back before continuing.");
            }

            _backup.CleanupTemporaryFiles(location.PluginsPath);

            foreach (var directory in _payload.Directories)
            {
                var target = PathSafety.ResolveUnderRoot(location.PluginsPath, directory);
                Directory.CreateDirectory(target);
            }

            progress?.Report(new InstallProgress(InstallStage.Validate, ValidateEnd));

            // ---- Backups --------------------------------------------------
            progress?.Report(new InstallProgress(InstallStage.Backup, ValidateEnd + 1));

            try
            {
                // The pre-BMTB restore point is created once and survives every repair.
                await _backup.CreateBackupAsync(location, controlled, BackupKind.Original, cancellationToken)
                    .ConfigureAwait(false);

                // Rollback snapshot for this operation, including repairs.
                await _backup.CreateBackupAsync(location, sessionPaths, BackupKind.Session, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Error("Backup creation failed. Installation cancelled before any file was modified.", ex);
                return Fail(operation, package,
                    "Backup could not be created. Installation was cancelled.",
                    ex.Message, rolledBack: false);
            }

            progress?.Report(new InstallProgress(InstallStage.Backup, BackupEnd));

            // Last point where cancelling is free.
            cancellationToken.ThrowIfCancellationRequested();

            // ---- Copy -----------------------------------------------------
            var totalBytes = Math.Max(1, entries.Sum(e => e.Length));
            long copiedBytes = 0;
            var copiedCount = 0;

            foreach (var entry in entries)
            {
                var destination = PathSafety.ResolveUnderRoot(location.PluginsPath, entry.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                filesTouched = true;
                await WriteVerifiedFileAsync(entry, destination, CancellationToken.None)
                    .ConfigureAwait(false);

                copiedBytes += entry.Length;
                copiedCount++;

                var percent = BackupEnd + (CopyEnd - BackupEnd) * copiedBytes / totalBytes;
                progress?.Report(new InstallProgress(entry.Stage, percent));

                if (DebugFailAfterFileCount is { } limit && copiedCount >= limit)
                {
                    throw new IOException(
                        $"Simulated installation failure after {copiedCount} file(s).");
                }
            }

            _log.Info($"Copied {copiedCount} controlled file(s), {copiedBytes:N0} bytes.");

            // ---- Verify ---------------------------------------------------
            progress?.Report(new InstallProgress(InstallStage.Verify, CopyEnd));

            long verifiedBytes = 0;
            var installedFiles = new List<InstalledFileEntry>();

            foreach (var entry in entries)
            {
                var destination = PathSafety.ResolveUnderRoot(location.PluginsPath, entry.RelativePath);

                if (!File.Exists(destination))
                {
                    throw new FileNotFoundException(
                        $"'{entry.RelativePath}' was missing after installation.", destination);
                }

                var onDisk = await _hash.ComputeFileHashAsync(destination, null, CancellationToken.None)
                    .ConfigureAwait(false);

                if (!HashService.HashesMatch(onDisk, entry.Sha256))
                {
                    throw new InvalidDataException($"File verification failed for '{entry.RelativePath}'.");
                }

                installedFiles.Add(new InstalledFileEntry
                {
                    RelativePath = entry.RelativePath,
                    Sha256 = entry.Sha256,
                    Length = new FileInfo(destination).Length
                });

                verifiedBytes += entry.Length;
                var percent = CopyEnd + (VerifyEnd - CopyEnd) * verifiedBytes / totalBytes;
                progress?.Report(new InstallProgress(InstallStage.Verify, percent));
            }

            _log.Info("Hash verification passed for every installed file.");

            // ---- Fingerprint ----------------------------------------------
            progress?.Report(new InstallProgress(InstallStage.Finish, VerifyEnd));

            var manifest = new InstallManifest
            {
                Package = package.FolderName(),
                FiveMPath = location.AppPath,
                InstalledUtc = DateTimeOffset.UtcNow,
                Files = installedFiles
            };

            await WriteInstallManifestAsync(location, manifest, CancellationToken.None).ConfigureAwait(false);

            _backup.CompleteSession(location);

            progress?.Report(new InstallProgress(InstallStage.Finish, 100));
            _log.Info($"{operation} completed successfully.");

            return InstallResult.Ok(operation, package);
        }
        catch (OperationCanceledException) when (!filesTouched)
        {
            _log.Info($"{operation} cancelled before any file was modified.");
            return new InstallResult(false, operation, package,
                "Installation cancelled. Nothing was changed.", null, false, Cancelled: true);
        }
        catch (Exception ex)
        {
            _log.Error($"{operation} failed.", ex);

            if (!filesTouched)
            {
                return Fail(operation, package, FriendlyMessage(ex), ex.ToString(), rolledBack: false);
            }

            var rolledBack = await TryRollbackAsync(location).ConfigureAwait(false);

            var message = rolledBack
                ? "Installation failed. Your previous files were restored successfully."
                : "Installation failed and the previous files could not be fully restored.";

            return new InstallResult(false, operation, package, message, ex.ToString(), rolledBack);
        }
    }

    /// Streams one embedded file to disk through a temporary file, hashing as it goes,
    /// then swaps it into place so a failed copy never leaves a half-written DLL.
    private async Task<string> WriteVerifiedFileAsync(
        PayloadEntry entry,
        string destination,
        CancellationToken cancellationToken)
    {
        var temporary = destination + TempSuffix;

        try
        {
            string hash;

            await using (var source = _payload.OpenPayloadStream(entry.ResourceName))
            await using (var target = new FileStream(
                             temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                             1024 * 256, useAsync: true))
            using (var sha = SHA256.Create())
            {
                var buffer = new byte[1024 * 256];

                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    sha.TransformBlock(buffer, 0, read, null, 0);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }

                sha.TransformFinalBlock(buffer, 0, 0);
                hash = Convert.ToHexString(sha.Hash!);

                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!HashService.HashesMatch(hash, entry.Sha256))
            {
                throw new InvalidDataException(
                    $"Payload verification failed while writing '{entry.RelativePath}'.");
            }

            // Replace only after the temp file hashes. A failed copy never overwrites the target.
            File.Move(temporary, destination, overwrite: true);
            return hash;
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private async Task<bool> TryRollbackAsync(FiveMLocation location)
    {
        try
        {
            var sessionDirectory = _backup.SessionBackupDirectory(location);
            var manifest = _backup.LoadManifest(sessionDirectory);

            if (manifest is null)
            {
                _log.Error("Rollback snapshot was unavailable; the plugins folder was left as-is.");
                return false;
            }

            await _backup.RestoreAsync(location, sessionDirectory, manifest).ConfigureAwait(false);
            _backup.CleanupTemporaryFiles(location.PluginsPath);
            _backup.DeleteSessionBackup(location);
            _log.Info("Rollback complete: the previous files were restored.");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Rollback failed.", ex);
            return false;
        }
    }

    private async Task WriteInstallManifestAsync(
        FiveMLocation location,
        InstallManifest manifest,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(location.PluginsPath, AppConstants.InstallManifestFileName);
        var temporary = path + TempSuffix;
        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        await File.WriteAllTextAsync(temporary, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
        _log.Info($"Installation fingerprint written for {manifest.Files.Count} file(s).");
    }

    private InstallResult Fail(
        InstallOperation operation,
        DlssPackageType package,
        string userMessage,
        string? detail,
        bool rolledBack)
    {
        _log.Warn($"{operation} stopped: {userMessage} {detail}");
        return new InstallResult(false, operation, package, userMessage, detail, rolledBack);
    }

    private static string FriendlyMessage(Exception exception) => exception switch
    {
        BackupMigrationException => "Your existing BMTB backup could not be moved to its new location, so nothing was changed.",
        UnauthorizedAccessException => "Unable to access selected folder.",
        FileNotFoundException => "One or more files could not be copied.",
        InvalidDataException => "File verification failed.",
        IOException => "One or more files could not be copied.",
        _ => "Installation failed."
    };

    /// Two backups plus one temporary copy per file in the worst case, with headroom.
    private static long RequiredFreeSpace(IReadOnlyList<PayloadEntry> entries)
    {
        var payloadBytes = entries.Sum(e => e.Length);
        return payloadBytes * 3 + 64L * 1024 * 1024;
    }

    private long? AvailableFreeSpace(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex)
        {
            _log.Warn($"Free disk space could not be determined: {ex.Message}");
            return null;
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
            // A leftover temporary file is not worth failing the operation.
        }
    }
}
