using System.Text.Json;
using BMTB.FiveMDLSSInstaller;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

public class InstallerSafetyTests
{
    [Theory]
    [InlineData(DlssPackageType.Rtx20_30_40)]
    [InlineData(DlssPackageType.Rtx50)]
    public async Task InstallWritesEveryFileAndRecordsAFingerprint(DlssPackageType package)
    {
        using var fixture = new FiveMFixture();

        var result = await fixture.InstallAsync(package);

        Assert.True(result.Success, result.TechnicalDetail);

        foreach (var entry in fixture.Payload.GetEntries(package))
        {
            Assert.True(fixture.PluginFileExists(entry.RelativePath), entry.RelativePath);

            var actual = await fixture.Hash.ComputeFileHashAsync(
                PathSafety.ResolveUnderRoot(fixture.PluginsPath, entry.RelativePath));

            Assert.Equal(entry.Sha256, actual);
        }

        Assert.True(File.Exists(Path.Combine(fixture.PluginsPath, AppConstants.InstallManifestFileName)));

        var status = await fixture.Status.GetStatusAsync(fixture.Location, package);
        Assert.Equal(InstallStatusKind.Healthy, status.Kind);
        Assert.Equal(package, status.InstalledPackage);

        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task InstallCreatesTheEmptyShaderFoldersReShadeExpects()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        foreach (var directory in fixture.Payload.Directories)
        {
            Assert.True(Directory.Exists(PathSafety.ResolveUnderRoot(fixture.PluginsPath, directory)), directory);
        }
    }

    [Fact]
    public async Task ExistingFilesAreBackedUpBeforeTheyAreReplaced()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        var manifest = fixture.Backup.LoadManifest(fixture.Backup.OriginalBackupDirectory(fixture.Location));
        Assert.NotNull(manifest);

        foreach (var file in FiveMFixture.PreExistingControlledFiles)
        {
            var entry = manifest!.Files.Single(f =>
                f.RelativePath.Equals(file, StringComparison.OrdinalIgnoreCase));

            Assert.True(entry.ExistedBeforeInstall);

            var backedUp = Path.Combine(
                fixture.Backup.OriginalBackupDirectory(fixture.Location), "files", file);

            Assert.Contains(FiveMFixture.OriginalMarker, File.ReadAllText(backedUp));
        }

        // Files the installer added must be flagged so a restore deletes them again.
        var added = manifest!.Files.Single(f =>
            f.RelativePath.Equals(PayloadService.GpuSpecificFileName, StringComparison.OrdinalIgnoreCase));

        Assert.False(added.ExistedBeforeInstall);
    }

    [Fact]
    public async Task RestorePutsOriginalsBackAndRemovesOnlyBmtbFiles()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();
        var result = await fixture.Restore.RestoreOriginalFilesAsync(fixture.Location);

        Assert.True(result.Success, result.TechnicalDetail);
        Assert.Equal("Previous FiveM files restored successfully.", result.UserMessage);

        foreach (var file in FiveMFixture.PreExistingControlledFiles)
        {
            Assert.True(fixture.PluginFileExists(file), file);
            Assert.Contains(FiveMFixture.OriginalMarker, fixture.ReadPluginFile(file));
        }

        Assert.False(fixture.PluginFileExists(PayloadService.GpuSpecificFileName));
        Assert.False(File.Exists(Path.Combine(fixture.PluginsPath, AppConstants.InstallManifestFileName)));

        // Restore must never wipe whole folders.
        Assert.True(Directory.Exists(fixture.PluginsPath));
        Assert.True(Directory.Exists(Path.Combine(fixture.PluginsPath, "reshade-shaders")));

        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task RestoreDeletesPayloadFilesWhenBackupCapturedAlreadyInstalledPayload()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        var backupDirectory = fixture.Backup.OriginalBackupDirectory(fixture.Location);
        var manifest = fixture.Backup.LoadManifest(backupDirectory)!;
        var payloadEntries = fixture.Payload.GetEntries(DlssPackageType.Rtx50)
            .ToDictionary(e => e.RelativePath, e => e.Sha256, StringComparer.OrdinalIgnoreCase);

        foreach (var entry in manifest.Files)
        {
            entry.ExistedBeforeInstall = true;
            entry.Sha256 = payloadEntries[entry.RelativePath];
        }

        WriteBackupManifest(backupDirectory, manifest);

        var result = await fixture.Restore.RestoreOriginalFilesAsync(fixture.Location);

        Assert.True(result.Success, result.TechnicalDetail);

        foreach (var entry in fixture.Payload.GetEntries(DlssPackageType.Rtx50))
        {
            Assert.False(fixture.PluginFileExists(entry.RelativePath), entry.RelativePath);
        }

        Assert.False(File.Exists(Path.Combine(fixture.PluginsPath, AppConstants.InstallManifestFileName)));
        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task AFailedInstallRollsBackToTheExactPreviousState()
    {
        using var fixture = new FiveMFixture();

        var before = Snapshot(fixture.PluginsPath);
        fixture.Installer.DebugFailAfterFileCount = 3;

        var result = await fixture.InstallAsync();

        Assert.False(result.Success);
        Assert.True(result.RolledBack);
        Assert.Contains("previous files were restored", result.UserMessage);

        Assert.Equal(before, Snapshot(fixture.PluginsPath));
        Assert.False(File.Exists(Path.Combine(fixture.PluginsPath, AppConstants.InstallManifestFileName)));

        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task AFailedRepairRollsBackToTheInstalledState()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();
        var afterInstall = Snapshot(fixture.PluginsPath);

        fixture.Installer.DebugFailAfterFileCount = 2;
        var repair = await fixture.InstallAsync(DlssPackageType.Rtx50, InstallOperation.Repair);

        Assert.False(repair.Success);
        Assert.True(repair.RolledBack);
        Assert.Equal(afterInstall, Snapshot(fixture.PluginsPath));
        Assert.True(File.Exists(Path.Combine(fixture.PluginsPath, AppConstants.InstallManifestFileName)));

        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task RepairReplacesDamagedFilesAndKeepsTheOriginalBackupIntact()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        var backupDirectory = fixture.Backup.OriginalBackupDirectory(fixture.Location);
        var backupCreatedAt = fixture.Backup.LoadManifest(backupDirectory)!.CreatedUtc;
        var backedUpOriginal = File.ReadAllText(Path.Combine(backupDirectory, "files", "dxgi.dll"));

        // Corrupt one controlled file, exactly like a partial FiveM update would.
        fixture.WritePluginFile("nvngx_dlss.dll", "CORRUPTED");
        File.Delete(PathSafety.ResolveUnderRoot(fixture.PluginsPath, "sl.dlss.dll"));

        var damaged = await fixture.Status.GetStatusAsync(fixture.Location, DlssPackageType.Rtx50);
        Assert.Equal(InstallStatusKind.MissingFiles, damaged.Kind);
        Assert.True(damaged.NeedsRepair);

        var repair = await fixture.InstallAsync(DlssPackageType.Rtx50, InstallOperation.Repair);
        Assert.True(repair.Success, repair.TechnicalDetail);

        var healthy = await fixture.Status.GetStatusAsync(fixture.Location, DlssPackageType.Rtx50);
        Assert.Equal(InstallStatusKind.Healthy, healthy.Kind);

        // The one pre-BMTB restore point must be untouched by the repair.
        Assert.Equal(backupCreatedAt, fixture.Backup.LoadManifest(backupDirectory)!.CreatedUtc);
        Assert.Equal(backedUpOriginal, File.ReadAllText(Path.Combine(backupDirectory, "files", "dxgi.dll")));
        Assert.Contains(FiveMFixture.OriginalMarker, backedUpOriginal);

        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task RepeatedRepairsStillRestoreThePreBmtbFiles()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        for (var i = 0; i < 5; i++)
        {
            fixture.WritePluginFile("dxgi.dll", $"CORRUPTED {i}");
            var repair = await fixture.InstallAsync(DlssPackageType.Rtx50, InstallOperation.Repair);
            Assert.True(repair.Success, repair.TechnicalDetail);
        }

        await fixture.Restore.RestoreOriginalFilesAsync(fixture.Location);

        Assert.Contains(FiveMFixture.OriginalMarker, fixture.ReadPluginFile("dxgi.dll"));
        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task SwitchingPackageReplacesTheGpuSpecificFileWithNoLeftovers()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync(DlssPackageType.Rtx20_30_40);
        Assert.Equal(
            fixture.Payload.GpuFileHash(DlssPackageType.Rtx20_30_40),
            await HashOf(fixture, PayloadService.GpuSpecificFileName));

        // Selecting the other package must be reported as a mismatch, not as healthy.
        var mismatch = await fixture.Status.GetStatusAsync(fixture.Location, DlssPackageType.Rtx50);
        Assert.Equal(InstallStatusKind.WrongGpuPackage, mismatch.Kind);

        await fixture.InstallAsync(DlssPackageType.Rtx50, InstallOperation.Repair);
        Assert.Equal(
            fixture.Payload.GpuFileHash(DlssPackageType.Rtx50),
            await HashOf(fixture, PayloadService.GpuSpecificFileName));

        var afterSwitch = await fixture.Status.GetStatusAsync(fixture.Location, DlssPackageType.Rtx50);
        Assert.Equal(InstallStatusKind.Healthy, afterSwitch.Kind);

        // And back again.
        await fixture.InstallAsync(DlssPackageType.Rtx20_30_40, InstallOperation.Repair);
        Assert.Equal(
            fixture.Payload.GpuFileHash(DlssPackageType.Rtx20_30_40),
            await HashOf(fixture, PayloadService.GpuSpecificFileName));

        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task ModifiedFilesAreReportedInsteadOfBeingCalledHealthy()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();
        fixture.WritePluginFile("ReShade.ini", "user edited this by hand");

        var status = await fixture.Status.GetStatusAsync(fixture.Location, DlssPackageType.Rtx50);

        Assert.Equal(InstallStatusKind.Modified, status.Kind);
        Assert.Contains("ReShade.ini", status.ProblemFiles);
    }

    [Fact]
    public async Task NoFingerprintMeansNotInstalledEvenWhenReShadeIsPresent()
    {
        using var fixture = new FiveMFixture();

        var status = await fixture.Status.GetStatusAsync(fixture.Location, DlssPackageType.Rtx50);

        Assert.Equal(InstallStatusKind.NotInstalled, status.Kind);
        Assert.True(fixture.Status.HasForeignGraphicsMod(fixture.Location, DlssPackageType.Rtx50));

        await fixture.InstallAsync();
        Assert.False(fixture.Status.HasForeignGraphicsMod(fixture.Location, DlssPackageType.Rtx50));
    }

    [Fact]
    public async Task AnUnsafePayloadPathIsRejectedBeforeAnyFileIsChanged()
    {
        using var fixture = new FiveMFixture();
        var before = Snapshot(fixture.PluginsPath);

        var installer = new InstallerService(
            fixture.Log, new HostilePayload(), fixture.Backup, fixture.Hash, fixture.Detection, fixture.Processes);

        var result = await installer.InstallAsync(
            fixture.Location, DlssPackageType.Rtx50, InstallOperation.Install);

        Assert.False(result.Success);
        Assert.False(result.RolledBack);
        Assert.Contains("invalid", result.UserMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, Snapshot(fixture.PluginsPath));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "evil.dll")));
        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task OriginalBackupBytesDoNotChangeAcrossRepairs()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        var backupFile = Path.Combine(
            fixture.Backup.OriginalBackupDirectory(fixture.Location), "files", "dxgi.dll");
        var originalHash = await fixture.Hash.ComputeFileHashAsync(backupFile);

        for (var i = 0; i < 3; i++)
        {
            fixture.WritePluginFile("dxgi.dll", $"CORRUPTED {i}");
            var repair = await fixture.InstallAsync(DlssPackageType.Rtx50, InstallOperation.Repair);
            Assert.True(repair.Success, repair.TechnicalDetail);
        }

        Assert.Equal(originalHash, await fixture.Hash.ComputeFileHashAsync(backupFile));
        Assert.Contains(FiveMFixture.OriginalMarker, File.ReadAllText(backupFile));
    }

    [Fact]
    public async Task ACorruptOriginalBackupIsRebuiltNotOverwrittenAndStillRestores()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        var backupDirectory = fixture.Backup.OriginalBackupDirectory(fixture.Location);
        var backupFile = Path.Combine(backupDirectory, "files", "dxgi.dll");
        var originalBytes = File.ReadAllText(backupFile);
        var manifestPath = Path.Combine(backupDirectory, "manifest.json");
        File.WriteAllText(manifestPath, "{ this is not backup json");

        Assert.True(fixture.Restore.CanRestore(fixture.Location));

        fixture.WritePluginFile("dxgi.dll", "CORRUPTED AFTER MANIFEST TAMPER");
        var repair = await fixture.InstallAsync(DlssPackageType.Rtx50, InstallOperation.Repair);

        Assert.True(repair.Success, repair.TechnicalDetail);
        Assert.Equal(originalBytes, File.ReadAllText(backupFile));
        Assert.Contains(FiveMFixture.OriginalMarker, originalBytes);
        Assert.Contains("not backup json", File.ReadAllText(manifestPath + ".damaged"));
        Assert.NotNull(fixture.Backup.LoadManifest(backupDirectory));

        // Install and restore must agree: the rebuilt backup still restores the originals.
        var restore = await fixture.Restore.RestoreOriginalFilesAsync(fixture.Location);

        Assert.True(restore.Success, restore.TechnicalDetail);
        foreach (var file in FiveMFixture.PreExistingControlledFiles)
        {
            Assert.Contains(FiveMFixture.OriginalMarker, fixture.ReadPluginFile(file));
        }

        Assert.False(fixture.PluginFileExists(PayloadService.GpuSpecificFileName));
        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task AGameUpdateAfterInstallIsRecognisedAsTheCauseOfMissingFiles()
    {
        using var fixture = new FiveMFixture();
        await fixture.InstallAsync();

        var status = await fixture.Status.GetStatusAsync(fixture.Location, DlssPackageType.Rtx50);
        Assert.Null(fixture.Status.GameUpdatedSince(fixture.Location, status.InstalledUtc));

        // BMTB's own fingerprint and payload files never count as a game update.
        File.SetLastWriteTimeUtc(
            Path.Combine(fixture.PluginsPath, AppConstants.InstallManifestFileName), DateTime.UtcNow.AddHours(1));
        Assert.Null(fixture.Status.GameUpdatedSince(fixture.Location, status.InstalledUtc));

        var updatedAt = DateTime.UtcNow.AddMinutes(30);
        File.SetLastWriteTimeUtc(Path.Combine(fixture.AppPath, "CitizenFX.ini"), updatedAt);
        File.Delete(Path.Combine(fixture.PluginsPath, PayloadService.GpuSpecificFileName));

        var after = await fixture.Status.GetStatusAsync(fixture.Location, DlssPackageType.Rtx50);
        var detected = fixture.Status.GameUpdatedSince(fixture.Location, after.InstalledUtc);

        Assert.Equal(InstallStatusKind.MissingFiles, after.Kind);
        Assert.NotNull(detected);
        Assert.True(Math.Abs((detected!.Value.UtcDateTime - updatedAt).TotalSeconds) < 2);
    }

    [Fact]
    public async Task TheFolderWatcherReportsABurstOfChangesOnce()
    {
        using var fixture = new FiveMFixture();
        using var watcher = new FolderChangeWatcher(fixture.PluginsPath, TimeSpan.FromMilliseconds(300));

        var notifications = 0;
        var settled = new TaskCompletionSource();
        watcher.Changed += (_, _) =>
        {
            Interlocked.Increment(ref notifications);
            settled.TrySetResult();
        };

        for (var i = 0; i < 10; i++)
        {
            fixture.WritePluginFile("dxgi.dll", $"FIVEM UPDATE {i}");
            await Task.Delay(20);
        }

        await settled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(700);

        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task RestoreReportsRealProgressThatOnlyMovesForward()
    {
        using var fixture = new FiveMFixture();
        await fixture.InstallAsync();

        var reports = new List<RestoreProgress>();
        var result = await fixture.Restore.RestoreOriginalFilesAsync(
            fixture.Location, new SyncProgress<RestoreProgress>(reports.Add));

        Assert.True(result.Success, result.TechnicalDetail);
        Assert.True(reports.Count > RestoreStageInfo.Ordered.Length);
        Assert.Equal(reports.Select(r => r.Percent).OrderBy(p => p), reports.Select(r => r.Percent));
        Assert.Equal(
            RestoreStageInfo.Ordered,
            reports.Select(r => r.Stage).Distinct());
        Assert.Equal(new RestoreProgress(RestoreStage.Finish, 100), reports[^1]);
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    [Fact]
    public async Task ADamagedBackupCopyStopsTheRestoreBeforeAnythingChanges()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();
        var before = Snapshot(fixture.PluginsPath);

        var backupFile = Path.Combine(
            fixture.Backup.OriginalBackupDirectory(fixture.Location), "files", "ReShade.ini");
        File.WriteAllText(backupFile, "BIT ROT");

        var result = await fixture.Restore.RestoreOriginalFilesAsync(fixture.Location);

        Assert.False(result.Success);
        Assert.Equal(before, Snapshot(fixture.PluginsPath));
        Assert.False(Directory.Exists(fixture.Backup.SessionBackupDirectory(fixture.Location)));
    }

    [Fact]
    public async Task AnInterruptedOperationIsRolledBackOnTheNextRun()
    {
        using var fixture = new FiveMFixture();

        var before = Snapshot(fixture.PluginsPath);
        var controlled = fixture.Payload.ControlledRelativePaths(DlssPackageType.Rtx50)
            .Append(AppConstants.InstallManifestFileName)
            .ToArray();

        // Simulate a crash mid-copy: snapshot taken, some files already replaced.
        await fixture.Backup.CreateBackupAsync(fixture.Location, controlled, BackupKind.Session);
        fixture.WritePluginFile("dxgi.dll", "HALF WRITTEN");
        fixture.WritePluginFile(PayloadService.GpuSpecificFileName, "HALF WRITTEN");

        var recovered = await fixture.Backup.RecoverInterruptedSessionAsync(fixture.Location);

        Assert.True(recovered);
        Assert.Equal(before, Snapshot(fixture.PluginsPath));
        Assert.False(Directory.Exists(fixture.Backup.SessionBackupDirectory(fixture.Location)));
    }

    [Fact]
    public async Task ACompletedOperationsLeftoverSnapshotIsNeverReapplied()
    {
        using var fixture = new FiveMFixture();

        var controlled = fixture.Payload.ControlledRelativePaths(DlssPackageType.Rtx50).ToArray();
        await fixture.Backup.CreateBackupAsync(fixture.Location, controlled, BackupKind.Session);
        File.WriteAllText(Path.Combine(fixture.Backup.SessionBackupDirectory(fixture.Location), "committed"), "done");

        fixture.WritePluginFile("dxgi.dll", "INSTALLED AFTER SNAPSHOT");

        var recovered = await fixture.Backup.RecoverInterruptedSessionAsync(fixture.Location);

        Assert.False(recovered);
        Assert.Equal("INSTALLED AFTER SNAPSHOT", fixture.ReadPluginFile("dxgi.dll"));
        Assert.False(Directory.Exists(fixture.Backup.SessionBackupDirectory(fixture.Location)));
    }

    [Fact]
    public async Task ANewlyControlledPathIsAddedToTheOriginalBackupWithoutTouchingOldEntries()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        var directory = fixture.Backup.OriginalBackupDirectory(fixture.Location);
        var before = fixture.Backup.LoadManifest(directory)!;
        fixture.WritePluginFile("new_payload_file.dll", FiveMFixture.OriginalMarker + " - new");

        var controlled = fixture.Payload.ControlledRelativePaths(DlssPackageType.Rtx50)
            .Append("new_payload_file.dll")
            .ToArray();
        var after = await fixture.Backup.CreateBackupAsync(fixture.Location, controlled, BackupKind.Original);

        Assert.Equal(before.Files.Count + 1, after.Files.Count);
        var added = after.Files.Single(f => f.RelativePath == "new_payload_file.dll");
        Assert.True(added.ExistedBeforeInstall);
        Assert.Contains(FiveMFixture.OriginalMarker,
            File.ReadAllText(Path.Combine(directory, "files", "new_payload_file.dll")));

        foreach (var file in FiveMFixture.PreExistingControlledFiles)
        {
            Assert.Contains(FiveMFixture.OriginalMarker, File.ReadAllText(Path.Combine(directory, "files", file)));
        }
    }

    [Fact]
    public async Task AJunctionInsideThePluginsFolderIsRefused()
    {
        using var fixture = new FiveMFixture();

        var outside = Path.Combine(fixture.Root, "Outside");
        Directory.CreateDirectory(outside);
        var shaders = Path.Combine(fixture.PluginsPath, "reshade-shaders");
        Directory.Delete(shaders, recursive: true);

        if (!TryCreateJunction(shaders, outside))
        {
            return;
        }

        var result = await fixture.InstallAsync();

        Assert.False(result.Success);
        Assert.False(result.RolledBack);
        Assert.Contains("link", result.UserMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        Assert.False(Directory.Exists(fixture.Backup.BackupRoot(fixture.Location)));

        Directory.Delete(shaders);
    }

    [Fact]
    public async Task ReleaseBuildsRefuseNonFiveMGameFolders()
    {
        using var fixture = new FiveMFixture();

        var gameFolder = Path.Combine(fixture.Root, "SomeGame");
        Directory.CreateDirectory(gameFolder);
        File.WriteAllBytes(Path.Combine(gameFolder, "SomeGame.exe"), new byte[4096]);

        var location = fixture.Detection.Validate(gameFolder, FiveMLocationSource.UserSelected);
        Assert.True(location.IsGenericGame, location.ValidationMessage);

        fixture.Installer.AllowGenericGames = false;
        var result = await fixture.Installer.InstallAsync(location, DlssPackageType.Rtx50, InstallOperation.Install);

        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(gameFolder, "dxgi.dll")));
        Assert.False(Directory.Exists(fixture.Backup.BackupRoot(location)));
    }

    [Fact]
    public async Task CancellingDuringPreparationIsReportedAsACancellation()
    {
        using var fixture = new FiveMFixture();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await fixture.Installer.InstallAsync(
            fixture.Location, DlssPackageType.Rtx50, InstallOperation.Install, null, cts.Token);

        Assert.False(result.Success);
        Assert.True(result.Cancelled);
        Assert.False(fixture.PluginFileExists(PayloadService.GpuSpecificFileName));
    }

    private static bool TryCreateJunction(string link, string target)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                ArgumentList = { "/c", "mklink", "/J", link, target },
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            process.WaitForExit(10_000);
            return Directory.Exists(link)
                   && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    [Fact]
    public async Task RestoreIgnoresPathTraversalEntriesInATamperedBackup()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();

        var backupDirectory = fixture.Backup.OriginalBackupDirectory(fixture.Location);
        var manifest = fixture.Backup.LoadManifest(backupDirectory)!;
        manifest.Files.Add(new BackupFileEntry
        {
            RelativePath = "..\\evil.dll",
            ExistedBeforeInstall = true
        });

        var escaped = Path.Combine(fixture.AppPath, "evil.dll");
        await fixture.Backup.RestoreAsync(fixture.Location, backupDirectory, manifest);

        Assert.False(File.Exists(escaped));
        Assert.True(Directory.Exists(fixture.PluginsPath));
        fixture.AssertUnrelatedFilesSurvived();
    }

    [Fact]
    public async Task InstallIsRefusedWhenTheFolderIsNotFiveM()
    {
        using var fixture = new FiveMFixture();

        var wrongFolder = Path.Combine(fixture.Root, "NotFiveM");
        Directory.CreateDirectory(Path.Combine(wrongFolder, "plugins"));

        var location = fixture.Detection.Validate(wrongFolder, FiveMLocationSource.UserSelected);
        Assert.False(location.IsValid);

        var result = await fixture.Installer.InstallAsync(location, DlssPackageType.Rtx50, InstallOperation.Install);

        Assert.False(result.Success);
        Assert.False(result.RolledBack);
        Assert.False(Directory.Exists(Path.Combine(wrongFolder, AppConstants.LegacyBackupFolderName)));
        Assert.False(Directory.Exists(fixture.BackupsRoot));
    }

    [Fact]
    public async Task NothingIsWrittenWhileFiveMIsRunning()
    {
        using var fixture = new FiveMFixture();
        fixture.Processes.RunningProcessName = "FiveM_b2699_GTAProcess";

        var result = await fixture.InstallAsync();

        Assert.False(result.Success);
        Assert.False(result.RolledBack);
        Assert.Contains("close FiveM", result.UserMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(fixture.AppPath, AppConstants.LegacyBackupFolderName)));
        Assert.False(Directory.Exists(fixture.BackupsRoot));
        Assert.False(fixture.PluginFileExists(PayloadService.GpuSpecificFileName));

        var report = await fixture.Health.EvaluateAsync(
            fixture.Location,
            GpuDetectionService.Classify("NVIDIA GeForce RTX 5070 Ti"),
            DlssPackageType.Rtx50,
            packageChosenManually: false);

        Assert.False(report.CanInstall);
        Assert.Equal(HealthCheckKind.FiveMClosed, report.FirstBlocker!.Kind);
    }

    [Fact]
    public async Task RestoreIsRefusedWhileFiveMIsRunning()
    {
        using var fixture = new FiveMFixture();

        await fixture.InstallAsync();
        fixture.Processes.RunningProcessName = "FiveM";

        var result = await fixture.Restore.RestoreOriginalFilesAsync(fixture.Location);

        Assert.False(result.Success);
        Assert.True(fixture.PluginFileExists(PayloadService.GpuSpecificFileName));
    }

    [Fact]
    public async Task HealthCheckBlocksOnlyOnRealProblems()
    {
        using var fixture = new FiveMFixture();

        var supported = GpuDetectionService.Classify("NVIDIA GeForce RTX 5070 Ti");
        var report = await fixture.Health.EvaluateAsync(
            fixture.Location, supported, DlssPackageType.Rtx50, packageChosenManually: false);

        Assert.True(report.CanInstall);
        Assert.Equal(6, report.Items.Count);
        Assert.All(report.Items, item => Assert.NotEqual(StatusLevel.Error, item.Level));

        // An unknown GPU is a warning the user can resolve manually, not a hard stop.
        var unknown = GpuDetectionService.Classify("Intel(R) UHD Graphics 770");
        var warned = await fixture.Health.EvaluateAsync(
            fixture.Location, unknown, DlssPackageType.Rtx50, packageChosenManually: true);

        Assert.True(warned.CanInstall);
        Assert.Contains(warned.Items, item => item.Level == StatusLevel.Warning);

        // A missing FiveM folder does block.
        var invalid = await fixture.Health.EvaluateAsync(
            FiveMLocation.NotFound, supported, DlssPackageType.Rtx50, packageChosenManually: false);

        Assert.False(invalid.CanInstall);
        Assert.Equal(HealthCheckKind.FiveM, invalid.FirstBlocker!.Kind);
    }

    private static async Task<string> HashOf(FiveMFixture fixture, string relativePath) =>
        await fixture.Hash.ComputeFileHashAsync(
            PathSafety.ResolveUnderRoot(fixture.PluginsPath, relativePath));

    /// Path plus content of every file under the plugins folder.
    private static Dictionary<string, string> Snapshot(string pluginsPath) =>
        Directory.EnumerateFiles(pluginsPath, "*", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetRelativePath(pluginsPath, path),
                File.ReadAllText,
                StringComparer.OrdinalIgnoreCase);

    private static void WriteBackupManifest(string backupDirectory, BackupManifest manifest)
    {
        var path = Path.Combine(backupDirectory, "manifest.json");
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }
}
