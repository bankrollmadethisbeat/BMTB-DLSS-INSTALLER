using System.Diagnostics;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Checks whether the selected game is running. The installer only ever asks the
/// user to close it; nothing is terminated automatically.
///
/// The check is virtual so tests are not affected by whatever happens to be running
/// on the machine executing them.
public class ProcessDetectionService
{
    private static readonly string[] FiveMProcessNamePrefixes =
    {
        "FiveM",
        "CitizenFX"
    };

    private readonly LoggingService _log;

    public ProcessDetectionService(LoggingService log)
    {
        _log = log;
    }

#if DEBUG
    /// Lets a developer exercise the install flow on a machine that has the game open.
    /// Never compiled into Release builds.
    public bool DebugPretendFiveMClosed { get; set; }
#endif

    public virtual bool IsFiveMRunning(out string? processName) =>
        IsNamedProcessRunning(FiveMProcessNamePrefixes, prefixMatch: true, out processName);

    public virtual bool IsGameRunning(FiveMLocation location, out string? processName)
    {
        if (location.Kind == GameKind.Generic)
        {
            return IsGenericGameRunning(location, out processName);
        }

        return IsFiveMRunning(out processName);
    }

    private bool IsGenericGameRunning(FiveMLocation location, out string? processName)
    {
        processName = null;

#if DEBUG
        if (DebugPretendFiveMClosed)
        {
            return false;
        }
#endif

        var names = location.LockProcessNames.Count > 0
            ? location.LockProcessNames
            : string.IsNullOrWhiteSpace(location.GameExecutableName)
                ? Array.Empty<string>()
                : new[] { Path.GetFileNameWithoutExtension(location.GameExecutableName) };

        if (names.Count == 0)
        {
            return false;
        }

        try
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    if (names.Any(name =>
                            process.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    {
                        processName = process.ProcessName;
                        return true;
                    }

                    if (ProcessIsInGameFolder(process, location.AppPath))
                    {
                        processName = process.ProcessName;
                        return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not enumerate running processes: {ex.Message}");
        }

        return false;
    }

    private bool IsNamedProcessRunning(IReadOnlyList<string> names, bool prefixMatch, out string? processName)
    {
        processName = null;

#if DEBUG
        if (DebugPretendFiveMClosed)
        {
            return false;
        }
#endif

        try
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    var name = process.ProcessName;

                    var matched = prefixMatch
                        ? names.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        : names.Any(candidate => name.Equals(candidate, StringComparison.OrdinalIgnoreCase));

                    if (matched)
                    {
                        processName = name;
                        return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not enumerate running processes: {ex.Message}");
        }

        return false;
    }

    private static bool ProcessIsInGameFolder(Process process, string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
        {
            return false;
        }

        try
        {
            var fileName = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return false;
            }

            var directory = Path.GetDirectoryName(fileName);
            return directory is not null && PathSafety.SamePath(directory, gameDirectory);
        }
        catch
        {
            return false;
        }
    }

    public Task<bool> IsFiveMRunningAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => IsFiveMRunning(out _), cancellationToken);
}
