namespace BMTB.FiveMDLSSInstaller.Models;

/// The one primary button on the dashboard. Derived from health + fingerprint,
/// never from a stored "installed" flag alone.
public sealed record DashboardAction(
    string PrimaryText,
    bool PrimaryEnabled,
    string ReadyMessage,
    InstallOperation Operation,
    bool ShowSecondaryRepair);

public static class DashboardActionPlanner
{
    public static DashboardAction Plan(
        HealthReport report,
        InstallStatus status,
        bool existingModsDetected,
        DlssPackageType selectedPackage)
    {
        if (!report.CanInstall)
        {
            var blocker = report.FirstBlocker?.Detail ?? "Some checks did not pass yet.";

            return new DashboardAction(
                status.NeedsRepair ? "REPAIR INSTALLATION" : "INSTALL DLSS 5",
                PrimaryEnabled: false,
                blocker,
                status.IsInstalled ? InstallOperation.Repair : InstallOperation.Install,
                ShowSecondaryRepair: false);
        }

        return status.Kind switch
        {
            InstallStatusKind.Healthy => new DashboardAction(
                "INSTALLATION HEALTHY",
                PrimaryEnabled: false,
                "All BMTB files match the installed package.",
                InstallOperation.Repair,
                ShowSecondaryRepair: true),

            InstallStatusKind.WrongGpuPackage => new DashboardAction(
                $"SWITCH TO {selectedPackage.ShortName().ToUpperInvariant()} PACKAGE",
                PrimaryEnabled: true,
                $"{status.InstalledPackage?.DisplayName() ?? "Another package"} is installed. " +
                $"Switching replaces it with {selectedPackage.DisplayName()}.",
                InstallOperation.Repair,
                ShowSecondaryRepair: false),

            InstallStatusKind.Modified or InstallStatusKind.MissingFiles => new DashboardAction(
                "REPAIR INSTALLATION",
                PrimaryEnabled: true,
                status.Kind == InstallStatusKind.MissingFiles
                    ? "Installation needs repair. Some BMTB files are missing, often after a game update."
                    : "Installation needs repair. Some BMTB files were changed after installation.",
                InstallOperation.Repair,
                ShowSecondaryRepair: false),

            _ => new DashboardAction(
                "INSTALL DLSS 5",
                PrimaryEnabled: true,
                existingModsDetected
                    ? "Existing graphics modification detected. A backup will be created automatically."
                    : "READY TO INSTALL",
                InstallOperation.Install,
                ShowSecondaryRepair: false)
        };
    }
}
