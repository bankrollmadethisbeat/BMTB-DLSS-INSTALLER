namespace BMTB.FiveMDLSSInstaller.Models;

public enum InstallStatusKind
{
    NotInstalled,
    Healthy,
    Modified,
    MissingFiles,
    WrongGpuPackage
}

public sealed record InstallStatus(
    InstallStatusKind Kind,
    DlssPackageType? InstalledPackage,
    DateTimeOffset? InstalledUtc,
    string? InstalledVersion,
    IReadOnlyList<string> ProblemFiles)
{
    public static readonly InstallStatus NotInstalled =
        new(InstallStatusKind.NotInstalled, null, null, null, Array.Empty<string>());

    public bool IsInstalled => Kind != InstallStatusKind.NotInstalled;

    public bool NeedsRepair => Kind is InstallStatusKind.Modified
        or InstallStatusKind.MissingFiles
        or InstallStatusKind.WrongGpuPackage;

    public string Headline => Kind switch
    {
        InstallStatusKind.Healthy => "Healthy",
        InstallStatusKind.Modified => "Modified",
        InstallStatusKind.MissingFiles => "Missing files",
        InstallStatusKind.WrongGpuPackage => "Wrong GPU package",
        _ => "Not installed"
    };

    public string Detail => Kind switch
    {
        InstallStatusKind.Healthy => "All BMTB files match the installed package.",
        InstallStatusKind.Modified => "Installation needs repair. Some BMTB files were changed after installation.",
        InstallStatusKind.MissingFiles => "Installation needs repair. Some BMTB files are missing, often after a game update.",
        InstallStatusKind.WrongGpuPackage => "The installed package does not match your selected GPU package.",
        _ => "DLSS 5 has not been installed by this utility yet."
    };
}
