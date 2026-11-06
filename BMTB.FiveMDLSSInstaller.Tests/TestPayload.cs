using System.Security.Cryptography;
using System.Text;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;

namespace BMTB.FiveMDLSSInstaller.Tests;

/// Stands in for the embedded 470 MB payload. Same shape as the real one: shared
/// files plus one GPU-specific nvngx_dlssnr.dll, so install, repair, rollback and
/// restore are exercised for real without the copy cost.
public class TestPayload : PayloadService
{
    private readonly Dictionary<string, byte[]> _content = new(StringComparer.OrdinalIgnoreCase);

    public TestPayload()
    {
        Add("payload/Common/dxgi.dll", "BMTB TEST dxgi");
        Add("payload/Common/ReShade.ini", "BMTB TEST ReShade.ini");
        Add("payload/Common/ReShadePreset.ini", "BMTB TEST ReShadePreset.ini");
        Add("payload/Common/nvngx_dlss.dll", "BMTB TEST nvngx_dlss");
        Add("payload/Common/sl.dlss.dll", "BMTB TEST sl.dlss");
        Add("payload/Common/renodx-dlss.addon64", "BMTB TEST renodx");
        Add($"payload/{DlssPackage.Rtx20_30_40FolderName}/{GpuSpecificFileName}", "BMTB TEST dlssnr 20/30/40");
        Add($"payload/{DlssPackage.Rtx50FolderName}/{GpuSpecificFileName}", "BMTB TEST dlssnr 50");
    }

    public override bool IsAvailable => true;

    public override IReadOnlyList<string> Directories { get; } = new[]
    {
        "reshade-shaders",
        "reshade-shaders/Shaders",
        "reshade-shaders/Textures"
    };

    public override IReadOnlyList<PayloadEntry> GetEntries(DlssPackageType package)
    {
        var entries = new List<PayloadEntry>();

        foreach (var (resource, bytes) in _content)
        {
            var folder = resource.Split('/')[1];

            if (!folder.Equals("Common", StringComparison.OrdinalIgnoreCase)
                && !folder.Equals(package.FolderName(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relativePath = resource[(resource.IndexOf('/', "payload/".Length) + 1)..];
            entries.Add(new PayloadEntry(relativePath, resource, Hash(bytes), bytes.Length,
                relativePath.StartsWith("nvngx", StringComparison.OrdinalIgnoreCase)
                    ? InstallStage.DlssFiles
                    : InstallStage.ReShadeConfig));
        }

        return entries.OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public override IReadOnlyList<string> ControlledRelativePaths(DlssPackageType package) =>
        GetEntries(package).Select(e => e.RelativePath).ToArray();

    public override string? ExpectedHash(DlssPackageType package, string relativePath) =>
        GetEntries(package)
            .FirstOrDefault(e => string.Equals(e.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase))
            ?.Sha256;

    public override string? GpuFileHash(DlssPackageType package) =>
        ExpectedHash(package, GpuSpecificFileName);

    public override Stream OpenPayloadStream(string resourceName) =>
        _content.TryGetValue(resourceName, out var bytes)
            ? new MemoryStream(bytes, writable: false)
            : throw new FileNotFoundException($"Test payload '{resourceName}' is missing.");

    private void Add(string resourceName, string content) =>
        _content[resourceName] = Encoding.UTF8.GetBytes(content);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}

/// Same files as TestPayload plus a path that would escape plugins if it were followed.
public sealed class HostilePayload : TestPayload
{
    public override IReadOnlyList<PayloadEntry> GetEntries(DlssPackageType package)
    {
        var entries = base.GetEntries(package).ToList();
        entries.Add(new PayloadEntry(
            "../evil.dll",
            "payload/Common/dxgi.dll",
            entries[0].Sha256,
            1,
            InstallStage.DlssFiles));
        return entries;
    }
}
