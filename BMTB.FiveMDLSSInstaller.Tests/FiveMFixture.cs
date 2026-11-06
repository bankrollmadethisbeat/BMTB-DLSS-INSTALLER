using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

/// Keeps results independent of whether the developer happens to have FiveM open.
public sealed class StubProcessDetection : ProcessDetectionService
{
    public StubProcessDetection(LoggingService log) : base(log)
    {
    }

    public string? RunningProcessName { get; set; }

    public override bool IsFiveMRunning(out string? processName)
    {
        processName = RunningProcessName;
        return RunningProcessName is not null;
    }

    public override bool IsGameRunning(FiveMLocation location, out string? processName)
    {
        processName = RunningProcessName;
        return RunningProcessName is not null;
    }
}

/// A disposable fake FiveM installation in the temp folder. Tests never touch a
/// real FiveM install or the shared TestData fixture.
public sealed class FiveMFixture : IDisposable
{
    public const string OriginalMarker = "TEST ORIGINAL FILE";
    public const string UnrelatedPlugin = "my_custom_fivem_plugin.dll";
    public const string UnrelatedShader = "reshade-shaders/Shaders/MyCustomShader.fx";

    public static readonly string[] PreExistingControlledFiles =
    {
        "dxgi.dll",
        "ReShade.ini",
        "ReShadePreset.ini",
        "nvngx_dlss.dll"
    };

    public FiveMFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "bmtb-tests", Guid.NewGuid().ToString("N"));
        AppPath = Path.Combine(Root, "FiveM.app");

        Directory.CreateDirectory(Path.Combine(AppPath, "plugins"));
        File.WriteAllText(Path.Combine(AppPath, "CitizenFX.ini"), "; " + OriginalMarker);

        foreach (var file in PreExistingControlledFiles)
        {
            WritePluginFile(file, $"{OriginalMarker} - {file}");
        }

        WritePluginFile(UnrelatedPlugin, "UNRELATED FILE - must survive everything");
        WritePluginFile(UnrelatedShader, "// UNRELATED FILE - must survive everything");

        Log = new LoggingService(Path.Combine(Root, "installer.log"));
        Hash = new HashService();
        Payload = new TestPayload();
        Detection = new FiveMDetectionService(Log);
        Processes = new StubProcessDetection(Log);
        BackupsRoot = Path.Combine(Root, "Backups");
        Backup = new BackupService(Log, Hash, BackupsRoot);
        Installer = new InstallerService(Log, Payload, Backup, Hash, Detection, Processes);
        Restore = new RestoreService(Log, Backup, Processes, Detection, Payload, Hash);
        Status = new InstallStatusService(Log, Hash, Payload);
        Health = new HealthCheckService(Detection, Processes, Backup, Payload);

        Location = Detection.Validate(AppPath, FiveMLocationSource.UserSelected);
    }

    public string Root { get; }

    public string AppPath { get; }

    public string PluginsPath => Path.Combine(AppPath, "plugins");

    /// Stands in for %LOCALAPPDATA%\BMTB\FiveMDLSS5\Backups.
    public string BackupsRoot { get; }

    public FiveMLocation Location { get; }

    public LoggingService Log { get; }

    public HashService Hash { get; }

    public TestPayload Payload { get; }

    public FiveMDetectionService Detection { get; }

    public StubProcessDetection Processes { get; }

    public BackupService Backup { get; }

    public InstallerService Installer { get; }

    public RestoreService Restore { get; }

    public InstallStatusService Status { get; }

    public HealthCheckService Health { get; }

    public void WritePluginFile(string relativePath, string contents)
    {
        var target = PathSafety.ResolveUnderRoot(PluginsPath, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, contents);
    }

    public string ReadPluginFile(string relativePath) =>
        File.ReadAllText(PathSafety.ResolveUnderRoot(PluginsPath, relativePath));

    public bool PluginFileExists(string relativePath) =>
        File.Exists(PathSafety.ResolveUnderRoot(PluginsPath, relativePath));

    public Task<InstallResult> InstallAsync(
        DlssPackageType package = DlssPackageType.Rtx50,
        InstallOperation operation = InstallOperation.Install) =>
        Installer.InstallAsync(Location, package, operation);

    public void AssertUnrelatedFilesSurvived()
    {
        Assert.True(PluginFileExists(UnrelatedPlugin), "The unrelated plugin was removed.");
        Assert.True(PluginFileExists(UnrelatedShader), "The unrelated shader was removed.");
        Assert.Contains("UNRELATED FILE", ReadPluginFile(UnrelatedPlugin));
        Assert.Contains("UNRELATED FILE", ReadPluginFile(UnrelatedShader));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch
        {
            // Temp cleanup is best effort.
        }
    }
}
