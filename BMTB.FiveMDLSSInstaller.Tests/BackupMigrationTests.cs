using BMTB.FiveMDLSSInstaller;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

/// Builds before 1.1 kept backups inside FiveM.app. These cover moving them to app
/// data without ever losing or replacing the user's only copy of their originals.
public class BackupMigrationTests
{
    /// Installs normally, then moves the backup to where older builds kept it.
    private static async Task<string> InstallWithLegacyBackupAsync(FiveMFixture fixture)
    {
        var result = await fixture.InstallAsync();
        Assert.True(result.Success, result.TechnicalDetail);

        var legacy = BackupService.LegacyBackupRoot(fixture.Location);
        Directory.Move(fixture.Backup.BackupRoot(fixture.Location), legacy);
        File.Delete(Path.Combine(legacy, "location.txt"));
        return legacy;
    }

    [Fact]
    public async Task ANewInstallKeepsItsBackupOutOfTheGameFolder()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        Assert.False(Directory.Exists(BackupService.LegacyBackupRoot(fixture.Location)));
        Assert.True(fixture.Backup.HasOriginalBackup(fixture.Location));
        Assert.StartsWith(fixture.BackupsRoot, fixture.Backup.OriginalBackupDirectory(fixture.Location));
        Assert.Equal(fixture.AppPath,
            File.ReadAllText(Path.Combine(fixture.Backup.BackupRoot(fixture.Location), "location.txt")));
    }

    [Fact]
    public async Task AnOldInGameBackupIsMovedAndStillRestoresTheOriginals()
    {
        using var fixture = new FiveMFixture();
        var legacy = await InstallWithLegacyBackupAsync(fixture);

        Assert.True(fixture.Backup.HasOriginalBackup(fixture.Location));

        var restore = await fixture.Restore.RestoreOriginalFilesAsync(fixture.Location);

        Assert.True(restore.Success, restore.TechnicalDetail);
        Assert.False(Directory.Exists(legacy));
        Assert.True(Directory.Exists(fixture.Backup.OriginalBackupDirectory(fixture.Location)));

        foreach (var file in FiveMFixture.PreExistingControlledFiles)
        {
            Assert.Contains(FiveMFixture.OriginalMarker, fixture.ReadPluginFile(file));
        }

        Assert.False(fixture.PluginFileExists(PayloadService.GpuSpecificFileName));
        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task ARepairAfterMigrationKeepsThePreBmtbOriginals()
    {
        using var fixture = new FiveMFixture();
        await InstallWithLegacyBackupAsync(fixture);

        fixture.WritePluginFile("dxgi.dll", "DAMAGED");
        var repair = await fixture.InstallAsync(DlssPackageType.Rtx50, InstallOperation.Repair);

        Assert.True(repair.Success, repair.TechnicalDetail);
        var saved = Path.Combine(fixture.Backup.OriginalBackupDirectory(fixture.Location), "files", "dxgi.dll");
        Assert.Contains(FiveMFixture.OriginalMarker, File.ReadAllText(saved));
    }

    [Fact]
    public async Task AFailedMoveLeavesTheOldBackupAloneAndStopsTheInstall()
    {
        using var fixture = new FiveMFixture();
        var legacy = await InstallWithLegacyBackupAsync(fixture);
        var savedDxgi = Path.Combine(legacy, "original", "files", "dxgi.dll");

        fixture.WritePluginFile("dxgi.dll", "DAMAGED");

        InstallResult blocked;
        using (new FileStream(savedDxgi, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            blocked = await fixture.InstallAsync(DlssPackageType.Rtx50, InstallOperation.Repair);
        }

        Assert.False(blocked.Success);
        Assert.False(blocked.RolledBack);
        Assert.Contains("could not be moved", blocked.UserMessage);
        Assert.Equal("DAMAGED", fixture.ReadPluginFile("dxgi.dll"));
        Assert.Contains(FiveMFixture.OriginalMarker, File.ReadAllText(savedDxgi));
        Assert.False(Directory.Exists(fixture.Backup.BackupRoot(fixture.Location)));
        Assert.False(Directory.Exists(fixture.Backup.BackupRoot(fixture.Location) + ".migrating"));

        // Once the file is free again, the move and the repair both go through.
        var retried = await fixture.InstallAsync(DlssPackageType.Rtx50, InstallOperation.Repair);

        Assert.True(retried.Success, retried.TechnicalDetail);
        Assert.False(Directory.Exists(legacy));
        Assert.Contains(FiveMFixture.OriginalMarker, File.ReadAllText(
            Path.Combine(fixture.Backup.OriginalBackupDirectory(fixture.Location), "files", "dxgi.dll")));
    }

    [Fact]
    public async Task AnOperationInterruptedUnderAnOldBuildIsStillRolledBack()
    {
        using var fixture = new FiveMFixture();
        await fixture.InstallAsync();

        var before = File.ReadAllText(Path.Combine(fixture.PluginsPath, "dxgi.dll"));
        await fixture.Backup.CreateBackupAsync(
            fixture.Location, new[] { "dxgi.dll" }, BackupKind.Session);

        var legacy = BackupService.LegacyBackupRoot(fixture.Location);
        Directory.Move(fixture.Backup.BackupRoot(fixture.Location), legacy);
        fixture.WritePluginFile("dxgi.dll", "HALF WRITTEN BY AN OLD BUILD");

        var recovered = await fixture.Backup.RecoverInterruptedSessionAsync(fixture.Location);

        Assert.True(recovered);
        Assert.Equal(before, fixture.ReadPluginFile("dxgi.dll"));
        Assert.False(Directory.Exists(legacy));
    }

    [Fact]
    public void TwoInstallsWithTheSameFolderNameGetSeparateBackups()
    {
        using var first = new FiveMFixture();
        using var second = new FiveMFixture();

        var service = new BackupService(first.Log, first.Hash, first.BackupsRoot);

        Assert.NotEqual(service.BackupRoot(first.Location), service.BackupRoot(second.Location));
        Assert.StartsWith(Path.Combine(first.BackupsRoot, "FiveM.app-"), service.BackupRoot(first.Location),
            StringComparison.OrdinalIgnoreCase);
    }
}
