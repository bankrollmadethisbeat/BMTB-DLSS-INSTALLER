using System.Text;
using System.Text.Json;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Two independent backups:
///   original - the one pre-BMTB restore point, written once and never overwritten
///   session  - a throwaway snapshot used to roll back the operation in progress
public sealed class BackupService
{
    public const string TempSuffix = ".bmtb-tmp";

    private const string ManifestFileName = "manifest.json";
    private const string FilesFolderName = "files";
    private const string CommittedMarkerFileName = "committed";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly LoggingService _log;
    private readonly HashService _hash;

    public BackupService(LoggingService log, HashService hash)
    {
        _log = log;
        _hash = hash;
    }

    public string OriginalBackupDirectory(FiveMLocation location) =>
        Path.Combine(location.BackupRootPath, "original");

    public string SessionBackupDirectory(FiveMLocation location) =>
        Path.Combine(location.BackupRootPath, "session");

    /// True when there is a restore point. A damaged manifest still counts, because
    /// LoadOriginalBackupAsync rebuilds it, so install and restore always agree.
    public bool HasOriginalBackup(FiveMLocation location) =>
        IsRecoverable(OriginalBackupDirectory(location));

    public BackupManifest? LoadManifest(string backupDirectory)
    {
        if (TryReadManifest(backupDirectory, out var manifest))
        {
            return manifest;
        }

        var manifestPath = Path.Combine(backupDirectory, ManifestFileName);
        if (File.Exists(manifestPath))
        {
            _log.Error($"Backup manifest could not be read: {manifestPath}");
        }

        return null;
    }

    /// The original backup, rebuilding a damaged manifest from the saved copies if needed.
    public async Task<BackupManifest?> LoadOriginalBackupAsync(
        FiveMLocation location,
        CancellationToken cancellationToken = default)
    {
        var directory = OriginalBackupDirectory(location);

        if (TryReadManifest(directory, out var manifest))
        {
            return manifest;
        }

        return IsRecoverable(directory)
            ? await RecoverOriginalManifestAsync(location, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// Copies every controlled file that currently exists into the backup, and records
    /// the files that do not exist so a restore knows to delete them again.
    public async Task<BackupManifest> CreateBackupAsync(
        FiveMLocation location,
        IReadOnlyList<string> controlledRelativePaths,
        BackupKind kind,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        var directory = kind == BackupKind.Original
            ? OriginalBackupDirectory(location)
            : SessionBackupDirectory(location);

        EnsureNoLinks(location, directory);

        if (kind == BackupKind.Original)
        {
            var existing = await LoadOriginalBackupAsync(location, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                return await ExtendOriginalBackupAsync(
                        location, directory, existing, controlledRelativePaths, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (File.Exists(Path.Combine(directory, ManifestFileName)))
            {
                // Present but unreadable, and nothing to rebuild it from. Never rewrite
                // the restore point with whatever is in plugins now.
                throw new InvalidDataException(
                    "The original BMTB backup record is damaged and could not be recovered.");
            }
        }

        if (kind == BackupKind.Session && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        var filesRoot = Path.Combine(directory, FilesFolderName);
        Directory.CreateDirectory(filesRoot);

        var manifest = new BackupManifest
        {
            Kind = kind.ToString(),
            FiveMPath = location.AppPath,
            CreatedUtc = DateTimeOffset.UtcNow
        };

        var done = 0;
        foreach (var relativePath in controlledRelativePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var entry = await BackupEntryAsync(location, filesRoot, relativePath, cancellationToken)
                .ConfigureAwait(false);

            if (entry is not null)
            {
                manifest.Files.Add(entry);
            }

            progress?.Report(++done / (double)Math.Max(1, controlledRelativePaths.Count));
        }

        await WriteManifestAsync(directory, manifest, cancellationToken).ConfigureAwait(false);

        var backedUp = manifest.Files.Count(f => f.ExistedBeforeInstall);
        _log.Info($"{kind} backup created: {backedUp} existing file(s) saved, " +
                  $"{manifest.Files.Count - backedUp} recorded as new.");

        return manifest;
    }

    /// The original backup is append-only: entries already recorded are never changed,
    /// but a path BMTB starts controlling later (a new payload file) is captured before
    /// it is first overwritten.
    private async Task<BackupManifest> ExtendOriginalBackupAsync(
        FiveMLocation location,
        string directory,
        BackupManifest existing,
        IReadOnlyList<string> controlledRelativePaths,
        CancellationToken cancellationToken)
    {
        var known = new HashSet<string>(
            existing.Files.Select(f => NormalizeRelative(f.RelativePath)),
            StringComparer.OrdinalIgnoreCase);

        var added = 0;
        var filesRoot = Path.Combine(directory, FilesFolderName);

        foreach (var relativePath in controlledRelativePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (known.Contains(NormalizeRelative(relativePath)))
            {
                continue;
            }

            var entry = await BackupEntryAsync(location, filesRoot, relativePath, cancellationToken)
                .ConfigureAwait(false);

            if (entry is not null)
            {
                existing.Files.Add(entry);
                known.Add(NormalizeRelative(relativePath));
                added++;
            }
        }

        if (added > 0)
        {
            await WriteManifestAsync(directory, existing, cancellationToken).ConfigureAwait(false);
            _log.Info($"Original pre-BMTB backup extended with {added} newly controlled path(s).");
        }
        else
        {
            _log.Info("Original pre-BMTB backup already exists and was left untouched.");
        }

        return existing;
    }

    private async Task<BackupFileEntry?> BackupEntryAsync(
        FiveMLocation location,
        string filesRoot,
        string relativePath,
        CancellationToken cancellationToken)
    {
        if (!PathSafety.TryResolveUnderRoot(location.PluginsPath, relativePath, out var source))
        {
            _log.Warn($"Skipping unsafe backup path: {relativePath}");
            return null;
        }

        var entry = new BackupFileEntry
        {
            RelativePath = relativePath,
            ExistedBeforeInstall = File.Exists(source)
        };

        if (!entry.ExistedBeforeInstall)
        {
            return entry;
        }

        if (!PathSafety.TryResolveUnderRoot(filesRoot, relativePath, out var destination))
        {
            _log.Warn($"Skipping unsafe backup copy: {relativePath}");
            return null;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        await CopyFileAsync(source, destination, cancellationToken).ConfigureAwait(false);
        entry.Sha256 = await _hash.ComputeFileHashAsync(destination, null, cancellationToken)
            .ConfigureAwait(false);

        return entry;
    }

    /// Rebuilds a damaged original manifest from the copies saved next to it. Only
    /// files that were actually saved are recorded, so the rebuilt manifest can put
    /// originals back but never deletes anything it cannot prove BMTB created.
    private async Task<BackupManifest?> RecoverOriginalManifestAsync(
        FiveMLocation location,
        CancellationToken cancellationToken)
    {
        var directory = OriginalBackupDirectory(location);
        var filesRoot = Path.Combine(directory, FilesFolderName);
        var manifestPath = Path.Combine(directory, ManifestFileName);

        try
        {
            EnsureNoLinks(location, filesRoot);

            var manifest = new BackupManifest
            {
                Kind = nameof(BackupKind.Original),
                FiveMPath = location.AppPath,
                CreatedUtc = File.Exists(manifestPath)
                    ? File.GetCreationTimeUtc(manifestPath)
                    : DateTimeOffset.UtcNow
            };

            var saved = Directory.Exists(filesRoot)
                ? Directory.GetFiles(filesRoot, "*", SearchOption.AllDirectories)
                : Array.Empty<string>();

            foreach (var file in saved)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (file.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var relativePath = Path.GetRelativePath(filesRoot, file).Replace('\\', '/');
                if (!PathSafety.IsSafeRelativePath(relativePath))
                {
                    continue;
                }

                manifest.Files.Add(new BackupFileEntry
                {
                    RelativePath = relativePath,
                    ExistedBeforeInstall = true,
                    Sha256 = await _hash.ComputeFileHashAsync(file, null, cancellationToken).ConfigureAwait(false)
                });
            }

            if (File.Exists(manifestPath))
            {
                File.Copy(manifestPath, manifestPath + ".damaged", overwrite: true);
            }

            await WriteManifestAsync(directory, manifest, cancellationToken).ConfigureAwait(false);
            _log.Warn($"Original backup manifest was damaged and has been rebuilt from {manifest.Files.Count} saved file(s).");
            return manifest;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Error("The damaged original backup manifest could not be rebuilt.", ex);
            return null;
        }
    }

    /// A damaged manifest can always be rebuilt: at worst it records no saved files,
    /// and restore then removes only files whose hash proves they are BMTB's.
    private static bool IsRecoverable(string directory) =>
        File.Exists(Path.Combine(directory, ManifestFileName));

    private static bool TryReadManifest(string backupDirectory, out BackupManifest manifest)
    {
        manifest = null!;
        var manifestPath = Path.Combine(backupDirectory, ManifestFileName);

        if (!File.Exists(manifestPath))
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(manifestPath);
            var parsed = JsonSerializer.Deserialize<BackupManifest>(stream);

            if (parsed?.Files is null)
            {
                return false;
            }

            manifest = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// Puts the plugins folder back exactly as the manifest describes. Files the
    /// installer created are deleted; unrelated files are never touched.
    ///
    /// When <paramref name="treatPayloadBackedUpFilesAsInstallerOwned"/> is true,
    /// a pre-install backup entry whose hash matches the embedded payload is treated
    /// as installer-owned (for example when BMTB was already present before the first
    /// backup was captured) and the file is deleted instead of being copied back.
    ///
    /// Every saved copy is checked against its recorded hash before anything changes,
    /// so a damaged backup stops the restore instead of half-applying it.
    public async Task<int> RestoreAsync(
        FiveMLocation location,
        string backupDirectory,
        BackupManifest manifest,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? payloadHashCandidatesByPath = null,
        bool treatPayloadBackedUpFilesAsInstallerOwned = false,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        var filesRoot = Path.Combine(backupDirectory, FilesFolderName);
        EnsureNoLinks(location, backupDirectory);

        var plan = new List<(BackupFileEntry Entry, string Target, string? Source)>();

        foreach (var entry in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!PathSafety.TryResolveUnderRoot(location.PluginsPath, entry.RelativePath, out var target))
            {
                _log.Warn($"Skipping unsafe backup entry: {entry.RelativePath}");
                continue;
            }

            if (PathSafety.HasReparsePointBelow(location.AppPath, target))
            {
                throw new IOException($"'{entry.RelativePath}' is behind a link; restore was stopped.");
            }

            // Never delete or replace whole folders. Restore only touches files.
            if (Directory.Exists(target) && !File.Exists(target))
            {
                _log.Warn($"Skipping directory backup entry: {entry.RelativePath}");
                continue;
            }

            if (entry.ExistedBeforeInstall
                && !(treatPayloadBackedUpFilesAsInstallerOwned && IsPayloadCopy(entry, payloadHashCandidatesByPath)))
            {
                if (!PathSafety.TryResolveUnderRoot(filesRoot, entry.RelativePath, out var source))
                {
                    _log.Warn($"Skipping unsafe backup copy: {entry.RelativePath}");
                    continue;
                }

                if (!File.Exists(source))
                {
                    _log.Warn($"Backup copy missing, leaving current file alone: {entry.RelativePath}");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(entry.Sha256))
                {
                    var saved = await _hash.ComputeFileHashAsync(source, null, cancellationToken)
                        .ConfigureAwait(false);

                    if (!HashService.HashesMatch(saved, entry.Sha256))
                    {
                        throw new InvalidDataException(
                            $"The saved copy of '{entry.RelativePath}' is damaged; restore was stopped before any change.");
                    }
                }

                plan.Add((entry, target, source));
            }
            else
            {
                plan.Add((entry, target, null));
            }
        }

        var changed = 0;
        var applied = 0;

        foreach (var (entry, target, source) in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(applied++ / (double)Math.Max(1, plan.Count));

            if (source is null)
            {
                if (File.Exists(target))
                {
                    File.Delete(target);
                    changed++;

                    if (entry.ExistedBeforeInstall)
                    {
                        _log.Info($"Removed installer-owned file recorded as pre-existing: {entry.RelativePath}");
                    }
                }

                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temporary = target + TempSuffix;
            try
            {
                await CopyFileAsync(source, temporary, cancellationToken).ConfigureAwait(false);
                File.Move(temporary, target, overwrite: true);
            }
            finally
            {
                TryDelete(temporary);
            }

            changed++;
        }

        progress?.Report(1);
        _log.Info($"Restore applied {changed} change(s) from {Path.GetFileName(backupDirectory)} backup.");
        return changed;
    }

    private static bool IsPayloadCopy(
        BackupFileEntry entry,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? payloadHashCandidatesByPath) =>
        payloadHashCandidatesByPath is not null
        && payloadHashCandidatesByPath.TryGetValue(entry.RelativePath, out var payloadHashes)
        && !string.IsNullOrWhiteSpace(entry.Sha256)
        && payloadHashes.Any(hash => HashService.HashesMatch(entry.Sha256, hash));

    /// Refuses to operate when the plugins folder, the backup folder, or anything
    /// between them and FiveM.app is a junction or symlink, which could redirect
    /// writes and deletes outside the game folder.
    public void EnsureNoLinks(FiveMLocation location, params string[] paths)
    {
        foreach (var path in paths.Append(location.PluginsPath).Append(location.BackupRootPath))
        {
            if (PathSafety.HasReparsePointBelow(location.AppPath, path))
            {
                throw new IOException(
                    $"'{path}' is a link to another location. BMTB only writes inside the real game folder.");
            }
        }
    }

    // ---------------------------------------------------------- session snapshot

    /// Marks the operation as finished, then removes its rollback snapshot. The marker
    /// is written first so a snapshot that cannot be deleted (antivirus lock) is never
    /// mistaken for an interrupted operation on the next launch.
    public void CompleteSession(FiveMLocation location)
    {
        var directory = SessionBackupDirectory(location);

        try
        {
            if (Directory.Exists(directory))
            {
                File.WriteAllText(Path.Combine(directory, CommittedMarkerFileName), DateTimeOffset.UtcNow.ToString("O"));
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not mark the operation as complete: {ex.Message}");
        }

        DeleteSessionBackup(location);
    }

    public void DeleteSessionBackup(FiveMLocation location)
    {
        var directory = SessionBackupDirectory(location);

        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not remove the temporary rollback snapshot: {ex.Message}");
        }
    }

    /// A rollback snapshot that survives to the next launch means an install, repair, or
    /// restore was interrupted (crash, power loss, kill). Put the files back to the state
    /// before that operation. Returns true when files were rolled back.
    public async Task<bool> RecoverInterruptedSessionAsync(
        FiveMLocation location,
        CancellationToken cancellationToken = default)
    {
        var directory = SessionBackupDirectory(location);

        if (!location.IsValid || !Directory.Exists(directory))
        {
            return false;
        }

        if (File.Exists(Path.Combine(directory, CommittedMarkerFileName)))
        {
            DeleteSessionBackup(location);
            return false;
        }

        if (!TryReadManifest(directory, out var manifest))
        {
            // The snapshot was still being written, so no game file had changed yet.
            _log.Warn("An incomplete rollback snapshot from an interrupted operation was discarded.");
            DeleteSessionBackup(location);
            return false;
        }

        _log.Warn("An interrupted operation was detected. Rolling back to the files from before it started.");
        await RestoreAsync(location, directory, manifest, cancellationToken: cancellationToken).ConfigureAwait(false);
        CleanupTemporaryFiles(location.PluginsPath);
        DeleteSessionBackup(location);
        _log.Info("Interrupted operation rolled back.");
        return true;
    }

    public void CleanupTemporaryFiles(string pluginsPath)
    {
        try
        {
            if (!Directory.Exists(pluginsPath))
            {
                return;
            }

            foreach (var leftover in Directory.EnumerateFiles(
                         pluginsPath, "*" + TempSuffix, SearchOption.AllDirectories))
            {
                TryDelete(leftover);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not clean leftover temporary files: {ex.Message}");
        }
    }

    private static string NormalizeRelative(string relativePath) => relativePath.Replace('\\', '/');

    private static async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 256, useAsync: true);

        await using var output = new FileStream(
            destination, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 256, useAsync: true);

        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteManifestAsync(
        string directory,
        BackupManifest manifest,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ManifestFileName);
        var temporary = path + TempSuffix;
        var json = JsonSerializer.Serialize(manifest, JsonOptions);

        try
        {
            await File.WriteAllTextAsync(temporary, json, Encoding.UTF8, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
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
            // Leftover temp files are cleaned on the next install.
        }
    }
}
