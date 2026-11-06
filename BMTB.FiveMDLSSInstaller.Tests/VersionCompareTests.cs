using BMTB.FiveMDLSSInstaller.Services;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

public class VersionCompareTests
{
    [Theory]
    [InlineData("1.0.1", "1.0.0")]
    [InlineData("1.1.0", "1.0.9")]
    [InlineData("v1.10.0", "1.9.0")]
    [InlineData("2.0.0", "1.9.9")]
    [InlineData("1.0.0.1", "1.0.0")]
    public void NewerReleasesAreDetected(string candidate, string current)
    {
        Assert.True(VersionUtil.IsNewer(candidate, current));
    }

    [Theory]
    [InlineData("1.0.0", "1.0.0")]
    [InlineData("v1.0.0", "1.0.0")]
    [InlineData("1.9.0", "1.10.0")]
    [InlineData("1.9.0", "2.0.0")]
    [InlineData("0.9.0", "1.0.0")]
    public void SameOrOlderReleasesNeverTriggerAnUpdate(string candidate, string current)
    {
        Assert.False(VersionUtil.IsNewer(candidate, current));
    }

    [Theory]
    [InlineData("not-a-version", "1.0.0")]
    [InlineData("", "1.0.0")]
    [InlineData(null, "1.0.0")]
    [InlineData("1.0.0", null)]
    public void UnreadableVersionsAreIgnoredRatherThanGuessed(string? candidate, string? current)
    {
        Assert.False(VersionUtil.IsNewer(candidate, current));
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2.3-beta.1", "1.2.3")]
    [InlineData("  V1.2.3  ", "1.2.3")]
    public void TagsAreNormalisedBeforeComparison(string tag, string expected)
    {
        Assert.Equal(expected, VersionUtil.Normalize(tag));
    }

    [Fact]
    public void SkippedVersionMatchingIgnoresTheVPrefix()
    {
        Assert.True(VersionUtil.SameVersion("v1.4.0", "1.4.0"));
        Assert.False(VersionUtil.SameVersion("1.4.0", "1.4.1"));
    }
}
