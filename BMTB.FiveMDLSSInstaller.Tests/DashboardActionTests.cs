using BMTB.FiveMDLSSInstaller.Models;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

public class DashboardActionTests
{
    private static HealthReport PassingHealth() => new(new[]
    {
        new HealthCheckItem(HealthCheckKind.FiveM, "FiveM", "Installation found", StatusLevel.Success),
        new HealthCheckItem(HealthCheckKind.Gpu, "NVIDIA RTX", "RTX 50 Series", StatusLevel.Success),
        new HealthCheckItem(HealthCheckKind.Package, "Correct Package", "RTX 50 matches your GPU", StatusLevel.Success),
        new HealthCheckItem(HealthCheckKind.WriteAccess, "Write Access", "Folder is writable", StatusLevel.Success),
        new HealthCheckItem(HealthCheckKind.FiveMClosed, "FiveM Closed", "No FiveM process running", StatusLevel.Success),
        new HealthCheckItem(HealthCheckKind.Backup, "Backup Ready", "Will be created automatically", StatusLevel.Success)
    });

    private static HealthReport BlockedHealth() => new(new[]
    {
        new HealthCheckItem(HealthCheckKind.FiveM, "FiveM", "Installation found", StatusLevel.Success),
        new HealthCheckItem(HealthCheckKind.Gpu, "NVIDIA RTX", "RTX 50 Series", StatusLevel.Success),
        new HealthCheckItem(HealthCheckKind.Package, "Correct Package", "RTX 50 matches your GPU", StatusLevel.Success),
        new HealthCheckItem(HealthCheckKind.WriteAccess, "Write Access", "Folder is writable", StatusLevel.Success),
        new HealthCheckItem(HealthCheckKind.FiveMClosed, "FiveM Closed",
            "FiveM is running. Close FiveM to continue.", StatusLevel.Error),
        new HealthCheckItem(HealthCheckKind.Backup, "Backup Ready", "Will be created automatically", StatusLevel.Success)
    });

    private static InstallStatus Status(InstallStatusKind kind, DlssPackageType? installed = null) =>
        new(kind, installed, DateTimeOffset.UtcNow, "1.0.0", Array.Empty<string>());

    [Fact]
    public void FreshInstallShowsReadyToInstall()
    {
        var action = DashboardActionPlanner.Plan(
            PassingHealth(), InstallStatus.NotInstalled, existingModsDetected: false, DlssPackageType.Rtx50);

        Assert.Equal("INSTALL DLSS 5", action.PrimaryText);
        Assert.True(action.PrimaryEnabled);
        Assert.Equal("READY TO INSTALL", action.ReadyMessage);
        Assert.Equal(InstallOperation.Install, action.Operation);
        Assert.False(action.ShowSecondaryRepair);
    }

    [Fact]
    public void ExistingGraphicsModsAreABackupNoteNotAnError()
    {
        var action = DashboardActionPlanner.Plan(
            PassingHealth(), InstallStatus.NotInstalled, existingModsDetected: true, DlssPackageType.Rtx50);

        Assert.Equal("INSTALL DLSS 5", action.PrimaryText);
        Assert.True(action.PrimaryEnabled);
        Assert.Contains("Existing graphics modification", action.ReadyMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("error", action.ReadyMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HealthyFingerprintDisablesThePrimaryButton()
    {
        var action = DashboardActionPlanner.Plan(
            PassingHealth(), Status(InstallStatusKind.Healthy, DlssPackageType.Rtx50),
            existingModsDetected: false, DlssPackageType.Rtx50);

        Assert.Equal("INSTALLATION HEALTHY", action.PrimaryText);
        Assert.False(action.PrimaryEnabled);
        Assert.True(action.ShowSecondaryRepair);
        Assert.Equal("Healthy", Status(InstallStatusKind.Healthy, DlssPackageType.Rtx50).Headline);
    }

    [Fact]
    public void MissingFilesAskForRepairNotInstalled()
    {
        var status = new InstallStatus(
            InstallStatusKind.MissingFiles, DlssPackageType.Rtx50, DateTimeOffset.UtcNow, "1.0.0",
            new[] { "nvngx_dlss.dll" });

        var action = DashboardActionPlanner.Plan(
            PassingHealth(), status, existingModsDetected: false, DlssPackageType.Rtx50);

        Assert.Equal("REPAIR INSTALLATION", action.PrimaryText);
        Assert.True(action.PrimaryEnabled);
        Assert.StartsWith("Installation needs repair", action.ReadyMessage);
        Assert.Equal("Missing files", status.Headline);
        Assert.True(status.NeedsRepair);
        Assert.False(action.ShowSecondaryRepair);
    }

    [Fact]
    public void ModifiedFilesAskForRepair()
    {
        var status = new InstallStatus(
            InstallStatusKind.Modified, DlssPackageType.Rtx50, DateTimeOffset.UtcNow, "1.0.0",
            new[] { "ReShade.ini" });

        var action = DashboardActionPlanner.Plan(
            PassingHealth(), status, existingModsDetected: false, DlssPackageType.Rtx50);

        Assert.Equal("REPAIR INSTALLATION", action.PrimaryText);
        Assert.True(action.PrimaryEnabled);
        Assert.StartsWith("Installation needs repair", action.ReadyMessage);
        Assert.Equal("Modified", status.Headline);
    }

    [Fact]
    public void WrongGpuPackageOffersASwitchToTheSelectedPackage()
    {
        var status = Status(InstallStatusKind.WrongGpuPackage, DlssPackageType.Rtx20_30_40);

        var to50 = DashboardActionPlanner.Plan(PassingHealth(), status, false, DlssPackageType.Rtx50);
        Assert.Equal("SWITCH TO RTX 50 PACKAGE", to50.PrimaryText);
        Assert.True(to50.PrimaryEnabled);
        Assert.Contains("RTX 50 Series", to50.ReadyMessage);

        var toLegacy = DashboardActionPlanner.Plan(
            PassingHealth(), Status(InstallStatusKind.WrongGpuPackage, DlssPackageType.Rtx50),
            false, DlssPackageType.Rtx20_30_40);

        Assert.Equal("SWITCH TO RTX 20/30/40 PACKAGE", toLegacy.PrimaryText);
    }

    [Fact]
    public void FiveMRunningDisablesInstallAndRepair()
    {
        var install = DashboardActionPlanner.Plan(
            BlockedHealth(), InstallStatus.NotInstalled, false, DlssPackageType.Rtx50);

        Assert.Equal("INSTALL DLSS 5", install.PrimaryText);
        Assert.False(install.PrimaryEnabled);
        Assert.Contains("running", install.ReadyMessage, StringComparison.OrdinalIgnoreCase);

        var repair = DashboardActionPlanner.Plan(
            BlockedHealth(), Status(InstallStatusKind.MissingFiles, DlssPackageType.Rtx50),
            false, DlssPackageType.Rtx50);

        Assert.Equal("REPAIR INSTALLATION", repair.PrimaryText);
        Assert.False(repair.PrimaryEnabled);
        Assert.False(repair.ShowSecondaryRepair);
    }

    [Fact]
    public void HealthChipsIncludeACheckOnSuccess()
    {
        var ok = new HealthCheckItem(HealthCheckKind.FiveM, "FiveM", "Installation found", StatusLevel.Success);
        var bad = new HealthCheckItem(HealthCheckKind.FiveM, "FiveM", "Not found", StatusLevel.Error);

        Assert.Equal("FiveM  ✓", ok.ChipText);
        Assert.Equal("FiveM", bad.ChipText);
        Assert.True(bad.Blocks);
        Assert.False(ok.Blocks);
    }
}
