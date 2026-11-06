using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

public class GpuDetectionTests
{
    [Theory]
    [InlineData("NVIDIA GeForce RTX 2060", 20)]
    [InlineData("NVIDIA GeForce RTX 2080 Ti", 20)]
    [InlineData("NVIDIA GeForce RTX 3060", 30)]
    [InlineData("NVIDIA GeForce RTX 3090 Ti", 30)]
    [InlineData("NVIDIA GeForce RTX 4060 Ti", 40)]
    [InlineData("NVIDIA GeForce RTX 4090", 40)]
    public void LegacySeriesUsesTheRtx20To40Package(string name, int series)
    {
        var result = GpuDetectionService.Classify(name);

        Assert.Equal(GpuSupport.SupportedRtx, result.Support);
        Assert.Equal(series, result.SeriesNumber);
        Assert.Equal(DlssPackageType.Rtx20_30_40, result.RecommendedPackage);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 5060 Ti")]
    [InlineData("NVIDIA GeForce RTX 5070")]
    [InlineData("NVIDIA GeForce RTX 5070 Ti")]
    [InlineData("NVIDIA GeForce RTX 5080")]
    [InlineData("NVIDIA GeForce RTX 5090")]
    public void FiftySeriesUsesTheRtx50Package(string name)
    {
        var result = GpuDetectionService.Classify(name);

        Assert.Equal(GpuSupport.SupportedRtx, result.Support);
        Assert.Equal(50, result.SeriesNumber);
        Assert.Equal(DlssPackageType.Rtx50, result.RecommendedPackage);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4070 Laptop GPU", 40)]
    [InlineData("NVIDIA RTX 3060", 30)]
    [InlineData("NVIDIA RTX 5080", 50)]
    public void ConsumerCardsWithoutTheGeForceWordAreStillRecognised(string name, int series)
    {
        var result = GpuDetectionService.Classify(name);

        Assert.Equal(GpuSupport.SupportedRtx, result.Support);
        Assert.Equal(series, result.SeriesNumber);
    }

    [Theory]
    [InlineData("NVIDIA GeForce GTX 1080 Ti")]
    [InlineData("NVIDIA Quadro RTX 5000")]
    [InlineData("NVIDIA RTX A4000")]
    [InlineData("NVIDIA RTX 2000 Ada Generation Laptop GPU")]
    [InlineData("NVIDIA RTX 5880 Ada Generation")]
    [InlineData("NVIDIA RTX 4000 SFF Ada Generation")]
    [InlineData("NVIDIA RTX 5000")]
    [InlineData("AMD Radeon RX 7900 XTX")]
    [InlineData("Intel(R) UHD Graphics 770")]
    [InlineData("Microsoft Basic Display Adapter")]
    public void NonGeForceRtxHardwareIsNeverSupported(string name)
    {
        var result = GpuDetectionService.Classify(name);

        Assert.NotEqual(GpuSupport.SupportedRtx, result.Support);
        Assert.Null(result.RecommendedPackage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingAdapterNameReportsDetectionFailure(string? name)
    {
        var result = GpuDetectionService.Classify(name);

        Assert.Equal(GpuSupport.DetectionFailed, result.Support);
        Assert.Null(result.RecommendedPackage);
    }
}
