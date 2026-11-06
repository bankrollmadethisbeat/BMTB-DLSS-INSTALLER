using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

/// Verifies the real embedded payload, not the substitute used by the installer
/// tests. This catches a broken build before it can ship: wrong resource names,
/// a stale hashes.json, or a package that was not re-prepared.
[Trait("Category", "Payload")]
public class EmbeddedPayloadTests
{
    private readonly PayloadService _payload = new();

    [Fact]
    public void ThePayloadIsEmbeddedInTheAssembly()
    {
        Assert.True(_payload.IsAvailable,
            "The embedded payload is missing. Run tools\\prepare-payload.ps1 and rebuild.");
    }

    [Theory]
    [InlineData(DlssPackageType.Rtx20_30_40)]
    [InlineData(DlssPackageType.Rtx50)]
    public void EveryPackageShipsTheExpectedFiles(DlssPackageType package)
    {
        var entries = _payload.GetEntries(package);

        Assert.Contains(entries, e => e.RelativePath.Equals("dxgi.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.RelativePath.Equals("ReShade.ini", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.RelativePath.Equals("renodx-dlss.addon64", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.RelativePath.Equals("nvngx_dlss.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.RelativePath.Equals(PayloadService.GpuSpecificFileName, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.RelativePath.StartsWith("sl.", StringComparison.OrdinalIgnoreCase));

        // Housekeeping files must never reach a user's FiveM folder.
        Assert.DoesNotContain(entries, e => e.RelativePath.Contains("desktop.ini", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, e => e.RelativePath.Contains("Tutorial", StringComparison.OrdinalIgnoreCase));

        // ReShadePreset.ini ships empty on purpose; every other file must have content.
        Assert.All(entries, entry =>
        {
            Assert.True(PathSafety.IsSafeRelativePath(entry.RelativePath), entry.RelativePath);
            Assert.Equal(64, entry.Sha256.Length);

            if (!entry.RelativePath.Equals("ReShadePreset.ini", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(entry.Length > 0, $"{entry.RelativePath} is empty in this build.");
            }
        });
    }

    [Fact]
    public void TheTwoPackagesDifferOnlyInTheGpuSpecificFile()
    {
        var legacy = _payload.GetEntries(DlssPackageType.Rtx20_30_40)
            .ToDictionary(e => e.RelativePath, e => e.Sha256, StringComparer.OrdinalIgnoreCase);

        var current = _payload.GetEntries(DlssPackageType.Rtx50)
            .ToDictionary(e => e.RelativePath, e => e.Sha256, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(legacy.Keys.OrderBy(k => k), current.Keys.OrderBy(k => k));

        var differing = legacy
            .Where(pair => !string.Equals(pair.Value, current[pair.Key], StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .ToArray();

        Assert.Equal(new[] { PayloadService.GpuSpecificFileName }, differing);
    }

    [Fact]
    public async Task EmbeddedFileContentsMatchTheRecordedHashes()
    {
        var hash = new HashService();

        // Small files only: this asserts the resource names and manifest line up
        // without re-hashing 470 MB on every test run.
        var entries = _payload.GetEntries(DlssPackageType.Rtx50)
            .Where(e => e.Length < 5 * 1024 * 1024)
            .ToArray();

        Assert.NotEmpty(entries);

        foreach (var entry in entries)
        {
            await using var stream = _payload.OpenPayloadStream(entry.ResourceName);
            var actual = await hash.ComputeHashAsync(stream);

            Assert.Equal(entry.Sha256, actual);
        }
    }

    [Fact]
    public void AnInstalledGpuFileCanBeTracedBackToItsPackage()
    {
        Assert.Equal(DlssPackageType.Rtx50,
            _payload.IdentifyPackageFromGpuFileHash(_payload.GpuFileHash(DlssPackageType.Rtx50)));

        Assert.Equal(DlssPackageType.Rtx20_30_40,
            _payload.IdentifyPackageFromGpuFileHash(_payload.GpuFileHash(DlssPackageType.Rtx20_30_40)));

        Assert.Null(_payload.IdentifyPackageFromGpuFileHash(new string('a', 64)));
        Assert.Null(_payload.IdentifyPackageFromGpuFileHash(null));
    }

    [Fact]
    public void TheEmptyShaderFoldersAreDeclared()
    {
        Assert.Contains("reshade-shaders/Shaders", _payload.Directories);
        Assert.Contains("reshade-shaders/Textures", _payload.Directories);
        Assert.All(_payload.Directories, d => Assert.True(PathSafety.IsSafeRelativePath(d)));
    }
}
