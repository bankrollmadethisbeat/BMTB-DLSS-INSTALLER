using System.Reflection;

namespace BMTB.FiveMDLSSInstaller;

// Single source of application identity. Version comes from the assembly, which
// comes from <Version> in the csproj, so there is nothing to keep in sync.
public static class AppConstants
{
    public const string AppName = "BMTB DLSS 5 Installer";
    public const string Publisher = "BMTB";
    public const string Tagline = "BMTB — Better Mechanics. Trusted Builds.";

    // Incremented alongside Version for support screenshots.
    public const int BuildNumber = 104;

    public const string InstallManifestFileName = "BMTB_DLSS5.install.json";
    /// Where builds before 1.1 kept backups, inside the game folder. Migrated on first use.
    public const string LegacyBackupFolderName = "BMTB_DLSS5_Backup";

    /// The test installer: any game folder, the game library, and the debug panel.
    /// Release builds only ever touch FiveM.
    public static bool IsDebugBuild { get; } =
#if DEBUG
        true;
#else
        false;
#endif

    public static string Version { get; } = ResolveVersion();

    public static string DisplayVersion => "v" + Version;

    public static string VersionWithBuild => $"v{Version} • Build {BuildNumber}";

    public static string Disclaimer =>
        "BMTB DLSS 5 Installer is an unofficial community utility.\n\n" +
        "It is not affiliated with, sponsored by, approved by, or endorsed by NVIDIA, Rockstar Games, " +
        "Take-Two Interactive, Cfx.re, FiveM, or any other game publisher. Third-party technologies and trademarks belong to " +
        "their respective owners.\n\n" +
#if DEBUG
        "Non-FiveM game support is experimental and is only present in the test installer. " +
        "The bundled files are a ReShade + RenoDX + DLSS package. " +
        "Some games, anti-cheat systems, Vulkan titles, or launcher layouts will not work.\n\n" +
#endif
        "BMTB does not own or claim authorship of the third-party files installed by this utility. " +
        "They are bundled purely for convenience.\n\n" +
        "RenoDX — created by shortfuse (clshortfuse). renodx-dlss.addon64\n" +
        "ReShade — created by crosire. dxgi.dll\n" +
        "FiveM DLSS 5 package — Marius PCMR. ReShade.ini, ReShadePreset.ini, and related configuration\n" +
        "NVIDIA DLSS / Streamline — NVIDIA Corporation. nvngx_*.dll and sl.*.dll files\n\n" +
        "BMTB does not claim ownership of third-party technologies distributed or used with the installer.";

    private static string ResolveVersion()
    {
        var assembly = typeof(AppConstants).Assembly;

        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            // Strip any source-revision suffix such as "1.0.0+abcdef".
            var plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }

        var version = assembly.GetName().Version;
        return version is null ? "1.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}
