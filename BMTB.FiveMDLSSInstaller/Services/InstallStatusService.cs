using System.Text.Json;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Reads the installation fingerprint and compares it against what is on disk, so
/// the dashboard can say Healthy, Modified, Missing Files or Wrong GPU Package
/// instead of simply "installed".
public sealed class InstallStatusService
{
    private readonly LoggingService _log;
    private readonly HashService _hash;
    private readonly PayloadService _payload;

    public InstallStatusService(LoggingService log, HashService hash, PayloadService payload)
    {
        _log = log;
        _hash = hash;
        _payload = payload;
    }

    /// Fast tile check for the Debug test library: this installer already wrote files.
    public bool HasBmtbInstall(FiveMLocation location)
    {
        if (!location.IsValid)
        {
            return false;
        }

        var manifestPath = Path.Combine(location.PluginsPath, AppConstants.InstallManifestFileName);
        if (File.Exists(manifestPath))
        {
            return true;
        }

        return File.Exists(Path.Combine(location.PluginsPath, "dxgi.dll"))
               && (File.Exists(Path.Combine(location.PluginsPath, "nvngx_dlss.dll"))
                   || File.Exists(Path.Combine(location.PluginsPath, "sl.interposer.dll")));
    }

    public InstallManifest? ReadManifest(FiveMLocation location)
    {
        if (!location.IsValid)
        {
            return null;
        }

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
            _log.Error("Installation fingerprint could not be read.", ex);
            return null;
        }
    }

    public async Task<InstallStatus> GetStatusAsync(
        FiveMLocation location,
        DlssPackageType selectedPackage,
        CancellationToken cancellationToken = default)
    {
        var manifest = ReadManifest(location);

        if (manifest is null || manifest.Files.Count == 0)
        {
            return InstallStatus.NotInstalled;
        }

        var installedPackage = manifest.PackageType;
        var missing = new List<string>();
        var modified = new List<string>();

        foreach (var entry in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!PathSafety.TryResolveUnderRoot(location.PluginsPath, entry.RelativePath, out var path))
            {
                continue;
            }

            if (!File.Exists(path))
            {
                missing.Add(entry.RelativePath);
                continue;
            }

            // Compare against the payload this build ships, falling back to the
            // hash recorded at install time for anything the payload no longer knows.
            var expected = _payload.ExpectedHash(installedPackage, entry.RelativePath) ?? entry.Sha256;
            var actual = await _hash.ComputeFileHashAsync(path, null, cancellationToken).ConfigureAwait(false);

            if (!HashService.HashesMatch(actual, expected))
            {
                modified.Add(entry.RelativePath);
            }
        }

        var kind = InstallStatusKind.Healthy;

        if (missing.Count > 0)
        {
            kind = InstallStatusKind.MissingFiles;
        }
        else if (modified.Count > 0)
        {
            kind = InstallStatusKind.Modified;
        }
        else if (installedPackage != selectedPackage)
        {
            kind = InstallStatusKind.WrongGpuPackage;
        }

        var problems = missing.Concat(modified).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        if (kind != InstallStatusKind.Healthy)
        {
            _log.Warn($"Installation status: {kind}. {problems.Length} file(s) affected.");
        }

        return new InstallStatus(kind, installedPackage, manifest.InstalledUtc, manifest.Version, problems);
    }

    /// When the game's own files (not BMTB's) were rewritten after BMTB installed,
    /// returns the time of the most recent change: the usual sign of a game update,
    /// which is also the usual reason BMTB files go missing. Null otherwise.
    public DateTimeOffset? GameUpdatedSince(FiveMLocation location, DateTimeOffset? installedUtc)
    {
        if (!location.IsValid || installedUtc is not { } since || !Directory.Exists(location.AppPath))
        {
            return null;
        }

        var bmtbOwned = new HashSet<string>(
            _payload.ControlledRelativePaths(DlssPackageType.Rtx50)
                .Concat(_payload.ControlledRelativePaths(DlssPackageType.Rtx20_30_40))
                .Append(AppConstants.InstallManifestFileName)
                .Select(path => Path.GetFileName(path)),
            StringComparer.OrdinalIgnoreCase);

        try
        {
            DateTimeOffset? latest = null;

            foreach (var file in Directory.EnumerateFiles(location.AppPath))
            {
                if (bmtbOwned.Contains(Path.GetFileName(file))
                    || file.EndsWith(BackupService.TempSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var written = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                if (written > since && (latest is null || written > latest))
                {
                    latest = written;
                }
            }

            return latest;
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not check for a game update: {ex.Message}");
            return null;
        }
    }

    /// True when controlled files already exist without a BMTB fingerprint, i.e. the
    /// user already has ReShade or another graphics modification installed.
    public bool HasForeignGraphicsMod(FiveMLocation location, DlssPackageType selectedPackage)
    {
        if (!location.IsValid || !Directory.Exists(location.PluginsPath))
        {
            return false;
        }

        if (ReadManifest(location) is not null)
        {
            return false;
        }

        foreach (var relativePath in _payload.ControlledRelativePaths(selectedPackage))
        {
            if (PathSafety.TryResolveUnderRoot(location.PluginsPath, relativePath, out var path)
                && File.Exists(path))
            {
                return true;
            }
        }

        return false;
    }
}
