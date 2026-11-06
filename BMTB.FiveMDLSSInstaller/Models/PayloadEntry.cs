namespace BMTB.FiveMDLSSInstaller.Models;

/// One embedded file that will be written under FiveM.app\plugins.
/// <paramref name="RelativePath"/> is always relative to the plugins folder.
public sealed record PayloadEntry(
    string RelativePath,
    string ResourceName,
    string Sha256,
    long Length,
    InstallStage Stage);
