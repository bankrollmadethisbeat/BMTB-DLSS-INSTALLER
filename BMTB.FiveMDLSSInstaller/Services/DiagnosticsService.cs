using System.Text;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Builds a plain-text report the user can copy when asking for help.
/// Local only: nothing is uploaded anywhere.
public sealed class DiagnosticsService
{
    private readonly LoggingService _log;
    private readonly FiveMDetectionService _detection;
    private readonly ProcessDetectionService _processes;
    private readonly InstallStatusService _status;
    private readonly BackupService _backup;
    private readonly PayloadService _payload;

    public DiagnosticsService(
        LoggingService log,
        FiveMDetectionService detection,
        ProcessDetectionService processes,
        InstallStatusService status,
        BackupService backup,
        PayloadService payload)
    {
        _log = log;
        _detection = detection;
        _processes = processes;
        _status = status;
        _backup = backup;
        _payload = payload;
    }

    public async Task<string> RunAsync(
        FiveMLocation location,
        GpuInfo? gpu,
        DlssPackageType selectedPackage,
        CancellationToken cancellationToken = default)
    {
        var report = new StringBuilder();

        report.AppendLine($"{AppConstants.AppName} diagnostics");
        report.AppendLine($"Version           {AppConstants.VersionWithBuild}");
        report.AppendLine($"Generated         {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        report.AppendLine($"Windows           {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "x64" : "x86")})");
        report.AppendLine();

        report.AppendLine("GRAPHICS");
        report.AppendLine($"  Detected        {gpu?.Name ?? "unknown"}");
        report.AppendLine($"  Support         {gpu?.Support.ToString() ?? "unknown"}");
        report.AppendLine($"  Recommended     {gpu?.RecommendedPackage?.DisplayName() ?? "none"}");
        report.AppendLine($"  Selected        {selectedPackage.DisplayName()}");
        report.AppendLine();

        report.AppendLine("GAME");
        report.AppendLine($"  Kind            {location.Kind}");
        report.AppendLine($"  Name            {location.ProductLabel}");
        report.AppendLine($"  Path            {(string.IsNullOrWhiteSpace(location.AppPath) ? "not set" : location.AppPath)}");
        report.AppendLine($"  Valid           {location.IsValid}");
        report.AppendLine($"  Source          {location.Source}");
        report.AppendLine($"  Install folder  {(location.IsValid && Directory.Exists(location.PluginsPath))}");
        report.AppendLine($"  Launcher        {location.LauncherPath ?? "not found"}");

        if (location.IsValid)
        {
            var writable = _detection.HasWriteAccess(location, out var accessMessage);
            report.AppendLine($"  Write access    {(writable ? "yes" : $"no - {accessMessage}")}");
        }

        var running = _processes.IsGameRunning(location, out var processName);
        report.AppendLine($"  Game running    {(running ? processName : "no")}");
        report.AppendLine();

        report.AppendLine("PAYLOAD");
        report.AppendLine($"  Embedded        {_payload.IsAvailable}");

        if (_payload.IsAvailable)
        {
            var entries = _payload.GetEntries(selectedPackage);
            report.AppendLine($"  Files           {entries.Count}");
            report.AppendLine($"  Bytes           {entries.Sum(e => e.Length):N0}");
        }

        report.AppendLine();
        report.AppendLine("INSTALLATION");

        if (!location.IsValid)
        {
            report.AppendLine("  Skipped, no valid game folder.");
        }
        else
        {
            var status = await _status.GetStatusAsync(location, selectedPackage, cancellationToken)
                .ConfigureAwait(false);

            report.AppendLine($"  Status          {status.Kind}");
            report.AppendLine($"  Installed pkg   {status.InstalledPackage?.DisplayName() ?? "none"}");
            report.AppendLine($"  Installed on    {status.InstalledUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "never"}");
            report.AppendLine($"  Installed by    {status.InstalledVersion ?? "n/a"}");
            report.AppendLine($"  Backup present  {_backup.HasOriginalBackup(location)}");

            if (status.ProblemFiles.Count > 0)
            {
                report.AppendLine("  Affected files:");
                foreach (var file in status.ProblemFiles)
                {
                    report.AppendLine($"    - {file}");
                }
            }

            var manifest = _status.ReadManifest(location);
            if (manifest is not null)
            {
                var missing = manifest.Files
                    .Where(f => PathSafety.TryResolveUnderRoot(location.PluginsPath, f.RelativePath, out var p)
                                && !File.Exists(p))
                    .Select(f => f.RelativePath)
                    .ToArray();

                report.AppendLine($"  Missing files   {missing.Length}");
                foreach (var file in missing)
                {
                    report.AppendLine($"    - {file}");
                }
            }
        }

        report.AppendLine();
        report.AppendLine("UPDATES");
        report.AppendLine($"  Channel         {UpdateConfig.UpdateChannel}");
        report.AppendLine($"  Configured      {UpdateConfig.IsConfigured}");
        report.AppendLine();
        report.AppendLine($"Log file: {_log.LogFilePath}");

        _log.Info("Diagnostics report generated.");
        return report.ToString();
    }
}
