namespace BMTB.FiveMDLSSInstaller.Models;

public enum DlssPackageType
{
    Rtx20_30_40,
    Rtx50
}

public static class DlssPackage
{
    public const string Rtx20_30_40FolderName = "RTX20_30_40";
    public const string Rtx50FolderName = "RTX50";

    public static string FolderName(this DlssPackageType package) => package switch
    {
        DlssPackageType.Rtx50 => Rtx50FolderName,
        _ => Rtx20_30_40FolderName
    };

    public static string DisplayName(this DlssPackageType package) => package switch
    {
        DlssPackageType.Rtx50 => "RTX 50 Series",
        _ => "RTX 20 / 30 / 40 Series"
    };

    public static string ShortName(this DlssPackageType package) => package switch
    {
        DlssPackageType.Rtx50 => "RTX 50",
        _ => "RTX 20/30/40"
    };

    public static DlssPackageType Parse(string? value) =>
        string.Equals(value, Rtx50FolderName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, nameof(DlssPackageType.Rtx50), StringComparison.OrdinalIgnoreCase)
            ? DlssPackageType.Rtx50
            : DlssPackageType.Rtx20_30_40;

    public static DlssPackageType Other(this DlssPackageType package) =>
        package == DlssPackageType.Rtx50 ? DlssPackageType.Rtx20_30_40 : DlssPackageType.Rtx50;
}
