using System.Text.Json.Serialization;

namespace BMTB.FiveMDLSSInstaller.Models;

/// One entry of the installation fingerprint written to plugins\BMTB_DLSS5.install.json.
public sealed class InstalledFileEntry
{
    [JsonPropertyName("relativePath")]
    public string RelativePath { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("length")]
    public long Length { get; set; }
}

/// Written only after every copied file has been verified.
public sealed class InstallManifest
{
    [JsonPropertyName("installer")]
    public string Installer { get; set; } = AppConstants.AppName;

    [JsonPropertyName("version")]
    public string Version { get; set; } = AppConstants.Version;

    [JsonPropertyName("package")]
    public string Package { get; set; } = DlssPackage.Rtx50FolderName;

    [JsonPropertyName("installedUtc")]
    public DateTimeOffset InstalledUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("fiveMPath")]
    public string FiveMPath { get; set; } = string.Empty;

    [JsonPropertyName("files")]
    public List<InstalledFileEntry> Files { get; set; } = new();

    [JsonIgnore]
    public DlssPackageType PackageType => DlssPackage.Parse(Package);
}

public sealed class BackupFileEntry
{
    [JsonPropertyName("relativePath")]
    public string RelativePath { get; set; } = string.Empty;

    /// False means the installer created this file, so restore deletes it.
    [JsonPropertyName("existedBeforeInstall")]
    public bool ExistedBeforeInstall { get; set; }

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }
}

public enum BackupKind
{
    /// The one pre-BMTB restore point. Never overwritten by a repair.
    Original,

    /// Throwaway snapshot used to roll back the operation in progress.
    Session
}

public sealed class BackupManifest
{
    [JsonPropertyName("installerVersion")]
    public string InstallerVersion { get; set; } = AppConstants.Version;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = nameof(BackupKind.Original);

    [JsonPropertyName("createdUtc")]
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("fiveMPath")]
    public string FiveMPath { get; set; } = string.Empty;

    [JsonPropertyName("files")]
    public List<BackupFileEntry> Files { get; set; } = new();
}
