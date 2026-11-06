using System.Management;
using System.Text.RegularExpressions;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Local-only GPU detection through WMI. No NVIDIA SDK, no network, nothing stored.
public sealed class GpuDetectionService
{
    private static readonly Regex GeForceRtxPattern = new(
        @"\bRTX\s*(\d{4})\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Professional and datacentre parts share the "RTX" brand but are not what
    // this utility targets, so they must not be classified as supported.
    private static readonly string[] NonGeForceMarkers =
    {
        "quadro", "tesla", "nvs ", "grid", "titan v", "a-series"
    };

    private static readonly string[] ProfessionalMarkers =
    {
        " ada", "generation", "blackwell", " pro"
    };

    private readonly LoggingService _log;

    public GpuDetectionService(LoggingService log)
    {
        _log = log;
    }

    /// Set by the Debug-only test panel to simulate hardware. Always null in Release.
    public string? SimulatedGpuName { get; set; }

    public async Task<GpuInfo> DetectAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(SimulatedGpuName))
        {
            var simulated = Classify(SimulatedGpuName);
            _log.Info($"GPU detection simulated: {SimulatedGpuName} -> {simulated.Support}");
            return simulated;
        }

        var names = await Task.Run(QueryAdapterNames, cancellationToken).ConfigureAwait(false);

        if (names.Count == 0)
        {
            _log.Warn("GPU detection failed: no display adapters were reported.");
            return GpuInfo.Failed("Graphics card could not be detected");
        }

        // Prefer a supported GeForce RTX card when several adapters exist
        // (laptops usually report the integrated GPU as well).
        var classified = names.Select(Classify).ToList();

        var supported = classified.FirstOrDefault(info => info.IsSupported);
        if (supported is not null)
        {
            _log.Info($"GPU detected: {supported.Name} -> {supported.RecommendedPackage?.FolderName()}");
            return supported;
        }

        var best = classified[0];
        _log.Warn($"No supported NVIDIA RTX GPU found. Detected: {best.Name}");
        return best;
    }

    private List<string> QueryAdapterNames()
    {
        var names = new List<string>();

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, Description FROM Win32_VideoController");

            foreach (var item in searcher.Get())
            {
                using var adapter = (ManagementObject)item;
                var name = adapter["Name"] as string ?? adapter["Description"] as string;

                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name.Trim());
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error("WMI graphics card query failed.", ex);
        }

        return names;
    }

    /// Pure classification, kept separate so it can be unit tested without WMI.
    public static GpuInfo Classify(string? adapterName)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
        {
            return GpuInfo.Failed("Graphics card could not be detected");
        }

        var name = adapterName.Trim();
        var lower = name.ToLowerInvariant();

        if (NonGeForceMarkers.Any(marker => lower.Contains(marker)))
        {
            return GpuInfo.Unsupported(name);
        }

        // "RTX A4000" style professional cards have a letter before the digits.
        if (Regex.IsMatch(name, @"\bRTX\s*A\d", RegexOptions.IgnoreCase))
        {
            return GpuInfo.Unsupported(name);
        }

        var match = GeForceRtxPattern.Match(name);
        if (!match.Success)
        {
            return GpuInfo.Unsupported(name);
        }

        if (!int.TryParse(match.Groups[1].Value, out var model))
        {
            return GpuInfo.Unsupported(name);
        }

        // Only consumer GeForce RTX cards are covered by the bundled packages. Some OEM
        // drivers drop the "GeForce" word, so those are accepted when the model number
        // is a consumer tier (xx50-xx90); workstation parts like "RTX 2000 Ada" end in 00.
        if (!lower.Contains("geforce")
            && (!lower.Contains("nvidia") || model % 100 < 50 || ProfessionalMarkers.Any(lower.Contains)))
        {
            return GpuInfo.Unsupported(name);
        }

        var series = model / 100;

        return series switch
        {
            20 or 30 or 40 => new GpuInfo(name, GpuSupport.SupportedRtx, series, DlssPackageType.Rtx20_30_40),
            50 => new GpuInfo(name, GpuSupport.SupportedRtx, series, DlssPackageType.Rtx50),
            _ => GpuInfo.Unsupported(name)
        };
    }
}
