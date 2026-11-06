namespace BMTB.FiveMDLSSInstaller.Models;

/// Visible checklist steps on the progress screen. Deliberately coarse:
/// users should never see individual DLL names.
public enum InstallStage
{
    Validate,
    Backup,
    DlssFiles,
    Streamline,
    RenoDx,
    ReShadeConfig,
    Verify,
    Finish
}

public static class InstallStageInfo
{
    public static string Label(this InstallStage stage) => stage switch
    {
        InstallStage.Validate => "Validated FiveM",
        InstallStage.Backup => "Backup created",
        InstallStage.DlssFiles => "DLSS files",
        InstallStage.Streamline => "Streamline components",
        InstallStage.RenoDx => "RenoDX",
        InstallStage.ReShadeConfig => "ReShade configuration",
        InstallStage.Verify => "Verification",
        _ => "Finishing installation"
    };

    public static string Message(this InstallStage stage) => stage switch
    {
        InstallStage.Validate => "Preparing installation...",
        InstallStage.Backup => "Creating backup...",
        InstallStage.DlssFiles => "Installing DLSS files...",
        InstallStage.Streamline => "Installing Streamline components...",
        InstallStage.RenoDx => "Installing RenoDX...",
        InstallStage.ReShadeConfig => "Installing ReShade configuration...",
        InstallStage.Verify => "Verifying files...",
        _ => "Finishing installation..."
    };

    public static readonly InstallStage[] Ordered =
    {
        InstallStage.Validate,
        InstallStage.Backup,
        InstallStage.DlssFiles,
        InstallStage.Streamline,
        InstallStage.RenoDx,
        InstallStage.ReShadeConfig,
        InstallStage.Verify,
        InstallStage.Finish
    };
}

public sealed record InstallProgress(InstallStage Stage, double Percent);

public enum InstallOperation
{
    Install,
    Repair,
    Restore
}

public sealed record InstallResult(
    bool Success,
    InstallOperation Operation,
    DlssPackageType Package,
    string? UserMessage,
    string? TechnicalDetail,
    bool RolledBack,
    bool Cancelled = false)
{
    public static InstallResult Ok(InstallOperation operation, DlssPackageType package) =>
        new(true, operation, package, null, null, false);
}
