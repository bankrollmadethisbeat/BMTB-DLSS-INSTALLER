using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// The pre-install health check shown above the primary button. Everything a user
/// needs to trust the install, with no technical dumps.
public sealed class HealthCheckService
{
    private readonly FiveMDetectionService _detection;
    private readonly ProcessDetectionService _processes;
    private readonly BackupService _backup;
    private readonly PayloadService _payload;

    public HealthCheckService(
        FiveMDetectionService detection,
        ProcessDetectionService processes,
        BackupService backup,
        PayloadService payload)
    {
        _detection = detection;
        _processes = processes;
        _backup = backup;
        _payload = payload;
    }

    public Task<HealthReport> EvaluateAsync(
        FiveMLocation location,
        GpuInfo? gpu,
        DlssPackageType selectedPackage,
        bool packageChosenManually,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Evaluate(location, gpu, selectedPackage, packageChosenManually), cancellationToken);

    public HealthReport Evaluate(
        FiveMLocation location,
        GpuInfo? gpu,
        DlssPackageType selectedPackage,
        bool packageChosenManually)
    {
        var items = new List<HealthCheckItem>
        {
            CheckGame(location),
            CheckGpu(gpu),
            CheckPackage(gpu, selectedPackage, packageChosenManually)
        };

        items.Add(CheckWriteAccess(location));
        items.Add(CheckGameClosed(location));
        items.Add(CheckBackup(location, selectedPackage));

        return new HealthReport(items);
    }

    private static HealthCheckItem CheckGame(FiveMLocation location) =>
        location.IsValid
            ? new HealthCheckItem(
                HealthCheckKind.FiveM,
                location.FoundCheckLabel,
                location.IsGenericGame
                    ? $"{location.ProductLabel} found"
                    : "Installation found",
                StatusLevel.Success)
            : new HealthCheckItem(HealthCheckKind.FiveM, location.FoundCheckLabel,
                location.ValidationMessage ?? "Not found", StatusLevel.Error);

    private static HealthCheckItem CheckGpu(GpuInfo? gpu) => gpu switch
    {
        null => new HealthCheckItem(HealthCheckKind.Gpu, "NVIDIA RTX", "Checking...", StatusLevel.Working),
        { Support: GpuSupport.SupportedRtx } => new HealthCheckItem(
            HealthCheckKind.Gpu, "NVIDIA RTX", gpu.SeriesDisplay, StatusLevel.Success),
        { Support: GpuSupport.UnsupportedGpu } => new HealthCheckItem(
            HealthCheckKind.Gpu, "NVIDIA RTX", "No supported RTX card detected", StatusLevel.Warning),
        _ => new HealthCheckItem(
            HealthCheckKind.Gpu, "NVIDIA RTX", "Detection failed, choose a package", StatusLevel.Warning)
    };

    private static HealthCheckItem CheckPackage(
        GpuInfo? gpu,
        DlssPackageType selectedPackage,
        bool packageChosenManually)
    {
        var recommended = gpu?.RecommendedPackage;

        if (recommended is null)
        {
            return new HealthCheckItem(HealthCheckKind.Package, "Correct Package",
                packageChosenManually
                    ? $"{selectedPackage.ShortName()} selected manually"
                    : $"{selectedPackage.ShortName()} needs confirming",
                packageChosenManually ? StatusLevel.Success : StatusLevel.Warning);
        }

        if (recommended == selectedPackage)
        {
            return new HealthCheckItem(HealthCheckKind.Package, "Correct Package",
                $"{selectedPackage.ShortName()} matches your GPU", StatusLevel.Success);
        }

        return new HealthCheckItem(HealthCheckKind.Package, "Correct Package",
            $"{selectedPackage.ShortName()} does not match your {recommended.Value.ShortName()} GPU",
            StatusLevel.Warning);
    }

    private HealthCheckItem CheckWriteAccess(FiveMLocation location)
    {
        if (!location.IsValid)
        {
            return new HealthCheckItem(HealthCheckKind.WriteAccess, "Write Access",
                "Waiting for a valid game folder", StatusLevel.Neutral);
        }

        return _detection.HasWriteAccess(location, out var message)
            ? new HealthCheckItem(HealthCheckKind.WriteAccess, "Write Access", "Folder is writable", StatusLevel.Success)
            : new HealthCheckItem(HealthCheckKind.WriteAccess, "Write Access", message, StatusLevel.Error);
    }

    private HealthCheckItem CheckGameClosed(FiveMLocation location)
    {
        var label = location.ClosedCheckLabel;
        var product = location.ProductLabel;

        return _processes.IsGameRunning(location, out var processName)
            ? new HealthCheckItem(HealthCheckKind.FiveMClosed, label,
                $"{processName} is running. Close {product} to continue.", StatusLevel.Error)
            : new HealthCheckItem(HealthCheckKind.FiveMClosed, label,
                $"No {product} process running", StatusLevel.Success);
    }

    private HealthCheckItem CheckBackup(FiveMLocation location, DlssPackageType selectedPackage)
    {
        if (!location.IsValid)
        {
            return new HealthCheckItem(HealthCheckKind.Backup, "Backup Ready",
                "Waiting for a valid game folder", StatusLevel.Neutral);
        }

        if (_backup.HasOriginalBackup(location))
        {
            return new HealthCheckItem(HealthCheckKind.Backup, "Backup Ready",
                "Original files already backed up", StatusLevel.Success);
        }

        if (!_payload.IsAvailable)
        {
            return new HealthCheckItem(HealthCheckKind.Backup, "Backup Ready",
                "Installer payload unavailable", StatusLevel.Error);
        }

        return new HealthCheckItem(HealthCheckKind.Backup, "Backup Ready",
            "Will be created automatically", StatusLevel.Success);
    }
}
