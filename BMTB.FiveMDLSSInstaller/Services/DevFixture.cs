#if DEBUG
namespace BMTB.FiveMDLSSInstaller.Services;

/// Development-only helper that creates and resets TestData\FakeFiveM so testing
/// never writes into a real FiveM installation. Excluded from Release builds.
public static class DevFixture
{
    private const string OriginalMarker = "TEST ORIGINAL FILE";

    private static readonly (string RelativePath, string Contents)[] Files =
    {
        ("plugins/dxgi.dll",
            OriginalMarker + " - dxgi.dll\r\nPlaceholder, not a real DLL.\r\n"),
        ("plugins/ReShade.ini",
            OriginalMarker + " - ReShade.ini\r\n[GENERAL]\r\nPresetPath=.\\ReShadePreset.ini\r\n"),
        ("plugins/ReShadePreset.ini",
            OriginalMarker + " - ReShadePreset.ini\r\nTechniques=\r\n"),
        ("plugins/nvngx_dlss.dll",
            OriginalMarker + " - nvngx_dlss.dll\r\nPlaceholder for an older DLSS DLL.\r\n"),
        ("plugins/my_custom_fivem_plugin.dll",
            "UNRELATED FILE - my_custom_fivem_plugin.dll\r\nMust never be touched.\r\n"),
        ("plugins/reshade-shaders/Shaders/MyCustomShader.fx",
            "// UNRELATED FILE - MyCustomShader.fx\r\ntechnique MyCustomShader { }\r\n"),
        ("CitizenFX.ini",
            "; " + OriginalMarker + "\r\n[Game]\r\nPathCache=\r\n")
    };

    /// Rebuilds the fixture from scratch, including removing anything a previous
    /// install left behind.
    public static string Recreate(LoggingService? log = null)
    {
        var root = Locate();

        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        return Create(root, log);
    }

    /// Creates the fixture only when it is missing, so existing test state survives.
    public static string? EnsureCreated(LoggingService? log = null)
    {
        try
        {
            var existing = FiveMDetectionService.FindDeveloperFixture();
            if (existing is not null)
            {
                return existing;
            }

            return Create(Locate(), log);
        }
        catch (Exception ex)
        {
            log?.Warn($"Developer fixture could not be created: {ex.Message}");
            return null;
        }
    }

    private static string Create(string root, LoggingService? log)
    {
        foreach (var (relativePath, contents) in Files)
        {
            var target = PathSafety.ResolveUnderRoot(root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, contents);
        }

        Directory.CreateDirectory(Path.Combine(root, "plugins", "reshade-shaders", "Textures"));

        log?.Info($"Developer FiveM fixture ready at {root}");
        return root;
    }

    /// Walks up from the build output to the repository copy of TestData, falling
    /// back to a folder beside the executable.
    private static string Locate()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        for (var depth = 0; depth < 8 && directory is not null; depth++)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "TestData")))
            {
                return Path.Combine(directory.FullName, "TestData", "FakeFiveM", "FiveM.app");
            }

            if (File.Exists(Path.Combine(directory.FullName, "BMTB.FiveMDLSSInstaller.sln")))
            {
                return Path.Combine(directory.FullName, "TestData", "FakeFiveM", "FiveM.app");
            }

            directory = directory.Parent;
        }

        return Path.Combine(AppContext.BaseDirectory, "TestData", "FakeFiveM", "FiveM.app");
    }
}
#endif
