namespace BMTB.FiveMDLSSInstaller.Models;

public enum GpuSupport
{
    /// A GeForce RTX card we ship a package for.
    SupportedRtx,

    /// A GPU was found but it is not a supported GeForce RTX card.
    UnsupportedGpu,

    /// Detection itself failed (no WMI answer, no adapters, exception).
    DetectionFailed
}

public sealed record GpuInfo(
    string Name,
    GpuSupport Support,
    int? SeriesNumber,
    DlssPackageType? RecommendedPackage)
{
    public static GpuInfo Failed(string reason) =>
        new(string.IsNullOrWhiteSpace(reason) ? "Unknown graphics card" : reason,
            GpuSupport.DetectionFailed, null, null);

    public static GpuInfo Unsupported(string name) =>
        new(name, GpuSupport.UnsupportedGpu, null, null);

    public bool IsSupported => Support == GpuSupport.SupportedRtx;

    /// e.g. "RTX 50 Series" for display next to the detected name.
    public string SeriesDisplay => SeriesNumber is null ? "Unknown series" : $"RTX {SeriesNumber} Series";
}
