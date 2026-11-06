using System.Diagnostics;

namespace BMTB.FiveMDLSSInstaller.Services;

/// The updater helper. It is not a separate download: the verified new EXE is
/// launched with --apply-update and performs the swap itself, with no PowerShell
/// and no console window. FiveM files are never touched here.
public static class UpdaterMode
{
    private static readonly TimeSpan WaitForExitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReplaceRetryWindow = TimeSpan.FromSeconds(20);

    public sealed record Request(int ProcessId, string TargetPath);

    public static Request? TryParse(string[] args)
    {
        if (args.Length == 0
            || !args.Any(a => a.Equals(UpdateApplyService.ApplyUpdateSwitch, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var processId = 0;
        string? target = null;

        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--pid", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(args[i + 1], out processId);
            }
            else if (args[i].Equals("--target", StringComparison.OrdinalIgnoreCase))
            {
                target = args[i + 1];
            }
        }

        return string.IsNullOrWhiteSpace(target) ? null : new Request(processId, target!);
    }

    /// Updater mode can be started by anything that can run the EXE, so the request
    /// is only honoured when it looks exactly like one produced by LaunchUpdater:
    /// a staged download replacing an existing copy of this same product.
    /// Returns null when the request is acceptable, otherwise the reason it is not.
    internal static string? Validate(Request request, string sourcePath, string updatesRoot)
    {
        var target = request.TargetPath;

        if (request.ProcessId <= 0)
        {
            return "no previous process id was supplied";
        }

        if (!Path.IsPathFullyQualified(target) || target.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return "the target is not a local absolute path";
        }

        if (!string.Equals(Path.GetExtension(target), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            return "the target is not an executable";
        }

        if (!PathSafety.IsUnder(updatesRoot, sourcePath))
        {
            return "the updater is not running from the update staging folder";
        }

        if (PathSafety.IsUnder(updatesRoot, target) || PathSafety.SamePath(sourcePath, target))
        {
            return "the target is inside the update staging folder";
        }

        if (!File.Exists(target))
        {
            return "the target does not exist";
        }

        if (File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
        {
            return "the target is a link";
        }

        if (!IsSameProduct(sourcePath, target))
        {
            return "the target is not a copy of this installer";
        }

        return null;
    }

    private static bool IsSameProduct(string sourcePath, string targetPath)
    {
        try
        {
            var source = FileVersionInfo.GetVersionInfo(sourcePath);
            var target = FileVersionInfo.GetVersionInfo(targetPath);

            return !string.IsNullOrWhiteSpace(source.ProductName)
                   && string.Equals(source.ProductName, target.ProductName, StringComparison.Ordinal)
                   && string.Equals(source.CompanyName, target.CompanyName, StringComparison.Ordinal)
                   && string.Equals(source.OriginalFilename, target.OriginalFilename, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// Waits for the old process, swaps the EXE, restarts it, and restores the
    /// previous EXE if anything goes wrong. Never leaves the user without a working app.
    public static void Run(Request request, LoggingService log)
    {
        var source = AppPaths.CurrentExecutablePath;
        var target = request.TargetPath;
        var backup = target + ".old";

        var rejection = Validate(request, source, AppPaths.UpdatesRoot);
        if (rejection is not null)
        {
            log.Error($"Updater mode refused to replace '{target}': {rejection}.");
            return;
        }

        if (!ProcessIsTargetOrGone(request.ProcessId, target, log))
        {
            log.Error($"Updater mode refused to replace '{target}': process {request.ProcessId} is a different program.");
            return;
        }

        log.Info($"Updater mode: replacing '{target}' with the downloaded {AppConstants.DisplayVersion}.");

        WaitForProcessExit(request.ProcessId, log);

        if (!File.Exists(source))
        {
            log.Error("Updater mode aborted: the downloaded executable is missing.");
            return;
        }

        var restored = false;

        try
        {
            if (File.Exists(target))
            {
                TryDelete(backup, log);
                File.Move(target, backup);
                restored = true;
            }

            CopyWithRetry(source, target, log);

            log.Info("Application executable replaced successfully.");
            restored = false;
            TryDelete(backup, log);

            StartApplication(target, log);
        }
        catch (Exception ex)
        {
            log.Error("Update replacement failed.", ex);

            if (restored && File.Exists(backup))
            {
                try
                {
                    if (File.Exists(target))
                    {
                        File.Delete(target);
                    }

                    File.Move(backup, target);
                    log.Info("Previous application executable was restored.");
                    StartApplication(target, log);
                }
                catch (Exception restoreEx)
                {
                    log.Error("The previous executable could not be restored.", restoreEx);
                }
            }
        }
    }

    /// The previous version normally exits right after launching us, so a missing
    /// process is expected. A live process must be running the EXE being replaced.
    private static bool ProcessIsTargetOrGone(int processId, string target, LoggingService log)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var path = process.MainModule?.FileName;
            return path is not null && PathSafety.SamePath(path, target);
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (Exception ex)
        {
            log.Warn($"Could not inspect process {processId}: {ex.Message}");
            return false;
        }
    }

    private static void WaitForProcessExit(int processId, LoggingService log)
    {
        if (processId <= 0)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.WaitForExit((int)WaitForExitTimeout.TotalMilliseconds))
            {
                log.Warn($"Previous process {processId} did not exit within the timeout.");
            }
        }
        catch (ArgumentException)
        {
            // Already gone, which is the normal case.
        }
        catch (Exception ex)
        {
            log.Warn($"Could not wait for the previous process: {ex.Message}");
        }
    }

    /// Windows may still hold a brief lock right after the old process exits.
    private static void CopyWithRetry(string source, string target, LoggingService log)
    {
        var deadline = DateTime.UtcNow + ReplaceRetryWindow;
        Exception? last = null;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                File.Copy(source, target, overwrite: true);
                return;
            }
            catch (IOException ex)
            {
                last = ex;
                Thread.Sleep(500);
            }
            catch (UnauthorizedAccessException ex)
            {
                last = ex;
                Thread.Sleep(500);
            }
        }

        throw last ?? new IOException($"'{target}' could not be replaced.");
    }

    private static void StartApplication(string path, LoggingService log)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory
            });

            log.Info("Updated application launched.");
        }
        catch (Exception ex)
        {
            log.Error("The updated application could not be launched.", ex);
        }
    }

    private static void TryDelete(string path, LoggingService log)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            log.Warn($"Could not delete '{path}': {ex.Message}");
        }
    }
}
