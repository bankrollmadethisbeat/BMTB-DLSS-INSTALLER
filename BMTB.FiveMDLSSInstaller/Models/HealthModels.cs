namespace BMTB.FiveMDLSSInstaller.Models;

public enum StatusLevel
{
    Neutral,
    Success,
    Warning,
    Error,
    Working
}

public enum HealthCheckKind
{
    FiveM,
    Gpu,
    Package,
    WriteAccess,
    FiveMClosed,
    Backup
}

public sealed record HealthCheckItem(
    HealthCheckKind Kind,
    string Label,
    string Detail,
    StatusLevel Level)
{
    /// Only failures that would corrupt or block file work stop the install.
    public bool Blocks => Level == StatusLevel.Error;

    /// Compact chip text: "FiveM ✓" on success so status is not colour-only.
    public string ChipText => Level == StatusLevel.Success ? Label + "  ✓" : Label;
}

public sealed record HealthReport(IReadOnlyList<HealthCheckItem> Items)
{
    public bool CanInstall => Items.All(i => !i.Blocks);

    public HealthCheckItem? FirstBlocker => Items.FirstOrDefault(i => i.Blocks);

    public static readonly HealthReport Empty = new(Array.Empty<HealthCheckItem>());
}
