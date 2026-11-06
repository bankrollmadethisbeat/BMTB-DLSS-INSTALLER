using BMTB.FiveMDLSSInstaller.Services;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

public class PathSafetyTests
{
    [Theory]
    [InlineData("dxgi.dll")]
    [InlineData("reshade-shaders/Shaders/Test.fx")]
    [InlineData("reshade-shaders\\Textures\\Test.png")]
    public void NormalPayloadPathsAreAccepted(string relativePath)
    {
        Assert.True(PathSafety.IsSafeRelativePath(relativePath));
    }

    [Theory]
    [InlineData("../evil.dll")]
    [InlineData("..\\..\\Windows\\System32\\evil.dll")]
    [InlineData("plugins/../../evil.dll")]
    [InlineData("foo/../bar.dll")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("reshade-shaders/../../../CitizenFX.ini")]
    [InlineData("C:\\Windows\\System32\\evil.dll")]
    [InlineData("/rooted.dll")]
    [InlineData("\\rooted.dll")]
    [InlineData("dxgi.dll:stream")]
    [InlineData("")]
    [InlineData(null)]
    public void TraversalAndRootedPathsAreRejected(string? relativePath)
    {
        Assert.False(PathSafety.IsSafeRelativePath(relativePath));
    }

    [Fact]
    public void ResolveKeepsEverythingUnderThePluginsFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "bmtb-tests", "FiveM.app", "plugins");

        Assert.True(PathSafety.TryResolveUnderRoot(root, "nvngx_dlss.dll", out var inside));
        Assert.StartsWith(root, inside, StringComparison.OrdinalIgnoreCase);

        Assert.False(PathSafety.TryResolveUnderRoot(root, "..\\escaped.dll", out _));
        Assert.False(PathSafety.TryResolveUnderRoot(root, "foo/../bar.dll", out _));
        Assert.False(PathSafety.TryResolveUnderRoot(root, "reshade-shaders/../../../CitizenFX.ini", out _));
        Assert.Throws<InvalidOperationException>(() => PathSafety.ResolveUnderRoot(root, "../escaped.dll"));
    }

    [Fact]
    public void TrailingSeparatorsDoNotChangeTheLocation()
    {
        var withoutSlash = @"C:\Users\User\AppData\Local\FiveM\FiveM.app";
        var withSlash = @"C:\Users\User\AppData\Local\FiveM\FiveM.app\";

        Assert.True(PathSafety.SamePath(withoutSlash, withSlash));
        Assert.Equal(PathSafety.Normalize(withoutSlash), PathSafety.Normalize(withSlash));
    }

    [Fact]
    public void DifferentFoldersAreNotTreatedAsEqual()
    {
        Assert.False(PathSafety.SamePath(@"C:\FiveM\FiveM.app", @"C:\FiveM\FiveM.app2"));
        Assert.False(PathSafety.SamePath(null, @"C:\FiveM"));
    }

    [Fact]
    public void LongPathsAreShortenedForDisplayButKeepTheTail()
    {
        var path = @"C:\Users\Bankroll\AppData\Local\FiveM\FiveM.app";
        var shortened = PathSafety.Shorten(path, 20);

        Assert.Contains("...", shortened);
        Assert.EndsWith("FiveM.app", shortened);
    }
}
