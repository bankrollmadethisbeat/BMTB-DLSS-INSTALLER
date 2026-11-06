using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Finds and validates a game install folder. FiveM.app is still auto-detected.
/// Any other DirectX game folder can be selected manually for this experimental build.
public sealed class FiveMDetectionService
{
    private static readonly string[] CommonGameSubfolders =
    {
        "bin\\x64",
        "bin\\Win64",
        "bin\\x64_plus",
        "Game",
        "Win64",
        "_retail_",
        "Binaries\\Win64",
        "Binaries",
        "x64"
    };

    private static readonly string[] IgnoredExecutableNames =
    {
        "uninstall", "unins000", "unins001", "setup", "installer",
        "crashpad", "crashhandler", "unitycrashhandler", "unitycrashhandler64",
        "easyanticheat", "easyanticheat_eos", "eac", "battleye",
        "vcredist", "vcredist_x64", "vcredist_x86", "dxsetup", "directx",
        "ue4prereqsetup_x64", "ueprereqsetup_x64", "dotnetfx",
        "notification_helper", "steamerrorreporter", "crashreporter",
        "redist", "vc_redist.x64", "vc_redist.x86",
        "battle.net", "galaxyclient", "ubisoftconnect", "upc",
        "eadesktop", "epicgameslauncher", "unrealeditor",
        "gamelaunchhelper", "riotclientservices", "riotclientux", "oculusclient"
    };

    private readonly LoggingService _log;

    public FiveMDetectionService(LoggingService log)
    {
        _log = log;
    }

    /// Folders that must never be accepted, even if they happen to contain a
    /// subfolder called "plugins" or a random .exe.
    private static IReadOnlyList<string> ForbiddenRoots { get; } = BuildForbiddenRoots();

    public FiveMLocation DetectDefault()
    {
#if DEBUG
        var fixture = FindDeveloperFixture();
        if (fixture is not null)
        {
            var fixtureLocation = Validate(fixture, FiveMLocationSource.DeveloperFixture);
            if (fixtureLocation.IsValid)
            {
                _log.Info($"Debug build: using developer FiveM fixture at {fixture}");
                return fixtureLocation;
            }
        }
#endif

        var standard = AppPaths.DefaultFiveMAppPath;
        if (Directory.Exists(standard))
        {
            var location = Validate(standard, FiveMLocationSource.DefaultLocalAppData);
            if (location.IsValid)
            {
                _log.Info($"FiveM detected at {location.AppPath}");
                return location;
            }

            _log.Warn($"Standard FiveM folder exists but failed validation: {location.ValidationMessage}");
            return location;
        }

        _log.Warn("FiveM was not found at the standard location.");
        return FiveMLocation.NotFound;
    }

    public FiveMLocation Validate(
        string? path,
        FiveMLocationSource source,
        string? displayName = null,
        string? launcherName = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return FiveMLocation.Invalid(string.Empty, "No folder was selected.", source);
        }

        string normalized;
        try
        {
            normalized = PathSafety.Normalize(path);
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not normalize the selected path: {ex.Message}");
            return FiveMLocation.Invalid(path, "That folder path could not be read.", source);
        }

        if (!Directory.Exists(normalized))
        {
            return FiveMLocation.Invalid(normalized, "That folder does not exist.", source);
        }

        if (IsForbidden(normalized))
        {
            return FiveMLocation.Invalid(
                normalized,
                "This folder cannot be used as a game install location.",
                source);
        }

        var fiveMRoot = TryPromoteFiveMRoot(normalized);
        if (fiveMRoot is not null && LooksLikeFiveMApp(fiveMRoot))
        {
            return new FiveMLocation
            {
                AppPath = fiveMRoot,
                IsValid = true,
                Source = source,
                Kind = GameKind.FiveM,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? "FiveM" : displayName,
                GameExecutableName = "FiveM.exe",
                LauncherName = launcherName ?? "FiveM",
                LockProcessNames = new[] { "FiveM", "CitizenFX" },
                ValidationMessage = "Valid FiveM installation",
                LauncherPath = FindLauncher(fiveMRoot)
            };
        }

        if (TryResolveGenericGame(normalized, out var gameDirectory, out var gameExe, out var lockNames))
        {
            var display = string.IsNullOrWhiteSpace(displayName)
                ? Path.GetFileNameWithoutExtension(gameExe)
                : displayName.Trim();
            _log.Info($"Generic game folder accepted: {gameDirectory} ({gameExe})");
            return new FiveMLocation
            {
                AppPath = gameDirectory,
                IsValid = true,
                Source = source,
                Kind = GameKind.Generic,
                DisplayName = display,
                GameExecutableName = Path.GetFileName(gameExe),
                LauncherName = launcherName,
                LockProcessNames = lockNames,
                ValidationMessage = $"Valid game folder ({display})",
                LauncherPath = Path.Combine(gameDirectory, Path.GetFileName(gameExe))
            };
        }

        return FiveMLocation.Invalid(
            normalized,
            "Select your FiveM.app folder, or the folder that contains the game executable.",
            source);
    }

    /// FiveM.app is recognised by its name plus at least one Cfx.re artefact.
    private static bool LooksLikeFiveMApp(string path)
    {
        var name = Path.GetFileName(path);
        var namedCorrectly = name.Equals("FiveM.app", StringComparison.OrdinalIgnoreCase);

        var hasCitizenFxIni = File.Exists(Path.Combine(path, "CitizenFX.ini"));
        var hasCitizenFolder = Directory.Exists(Path.Combine(path, "citizen"));
        var hasBinaries = Directory.EnumerateFiles(path, "FiveM*.exe").Any()
                          || File.Exists(Path.Combine(path, "CoreRT.dll"))
                          || Directory.Exists(Path.Combine(path, "data"));

        // The folder name alone is not enough for a random folder someone renamed,
        // but a genuine FiveM.app always has at least one of these markers.
        return namedCorrectly && (hasCitizenFxIni || hasCitizenFolder || hasBinaries)
               || hasCitizenFxIni && hasCitizenFolder;
    }

    private static string? TryPromoteFiveMRoot(string path)
    {
        if (LooksLikeFiveMApp(path))
        {
            return path;
        }

        var name = Path.GetFileName(path);
        if (name.Equals("plugins", StringComparison.OrdinalIgnoreCase))
        {
            var parent = Directory.GetParent(path)?.FullName;
            if (!string.IsNullOrWhiteSpace(parent) && LooksLikeFiveMApp(parent))
            {
                return PathSafety.Normalize(parent);
            }
        }

        return null;
    }

    private static bool TryResolveGenericGame(
        string path,
        out string gameDirectory,
        out string gameExeName,
        out IReadOnlyList<string> lockProcessNames)
    {
        gameDirectory = string.Empty;
        gameExeName = string.Empty;
        lockProcessNames = Array.Empty<string>();

        var searchRoots = new List<string> { path };
        foreach (var relative in CommonGameSubfolders)
        {
            searchRoots.Add(Path.Combine(path, relative));
        }

        string? chosenDirectory = null;
        string? chosenExe = null;

        foreach (var root in searchRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            var exes = SafeTopLevelGameExecutables(root);
            if (exes.Count == 0)
            {
                continue;
            }

            var best = exes
                .OrderByDescending(file => new FileInfo(file).Length)
                .ThenBy(file => file, StringComparer.OrdinalIgnoreCase)
                .First();

            // Prefer an executable sitting in the folder the user actually picked.
            if (PathSafety.SamePath(root, path))
            {
                chosenDirectory = root;
                chosenExe = best;
                break;
            }

            if (chosenDirectory is null)
            {
                chosenDirectory = root;
                chosenExe = best;
            }
        }

        if (chosenDirectory is null || chosenExe is null || LooksLikeEngineOrLauncherFolder(chosenDirectory))
        {
            return false;
        }

        gameDirectory = PathSafety.Normalize(chosenDirectory);
        gameExeName = Path.GetFileName(chosenExe);
        lockProcessNames = SafeTopLevelGameExecutables(gameDirectory)
            .Select(file => Path.GetFileNameWithoutExtension(file))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return true;
    }

    private static List<string> SafeTopLevelGameExecutables(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.exe")
                .Where(file => !IsIgnoredExecutable(file))
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    private static bool IsIgnoredExecutable(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name))
        {
            return true;
        }

        if (IgnoredExecutableNames.Any(ignored =>
                name.Equals(ignored, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(ignored, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return name.EndsWith("Launcher", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith("Installer", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith("Setup", StringComparison.OrdinalIgnoreCase)
               || name.Contains("UnrealEditor", StringComparison.OrdinalIgnoreCase)
               || name.Contains("UnrealGame-", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeEngineOrLauncherFolder(string directory)
    {
        return directory.Contains(@"\Engine\Binaries\", StringComparison.OrdinalIgnoreCase)
               || directory.Contains(@"\Epic Games\Launcher\", StringComparison.OrdinalIgnoreCase)
               || Path.GetFileName(directory).StartsWith("UE_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsForbidden(string path)
    {
        var normalized = PathSafety.Normalize(path);

        // A drive root is never a game install.
        var root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root) && PathSafety.SamePath(root, normalized))
        {
            return true;
        }

        if (ForbiddenRoots.Any(forbidden => PathSafety.SamePath(forbidden, normalized)))
        {
            return true;
        }

        return ForbiddenRoots.Any(forbidden => IsUnderFolder(normalized, forbidden)
                                               && IsWindowsProtectedFolder(forbidden));
    }

    private static bool IsWindowsProtectedFolder(string folder)
    {
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            return PathSafety.SamePath(folder, windows) || PathSafety.SamePath(folder, system);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUnderFolder(string path, string parent)
    {
        var parentWithSeparator = parent.EndsWith(Path.DirectorySeparatorChar)
            ? parent
            : parent + Path.DirectorySeparatorChar;

        return path.StartsWith(parentWithSeparator, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> BuildForbiddenRoots()
    {
        var folders = new[]
        {
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.Personal,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData
        };

        var results = new List<string>();

        foreach (var folder in folders)
        {
            try
            {
                var path = Environment.GetFolderPath(folder);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    results.Add(PathSafety.Normalize(path));
                }
            }
            catch
            {
                // Ignore folders this Windows install does not expose.
            }
        }

        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                results.Add(PathSafety.Normalize(Path.Combine(profile, "Downloads")));
            }
        }
        catch
        {
            // Not fatal.
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// FiveM.exe normally sits one level above FiveM.app.
    public string? FindLauncher(string fiveMAppPath)
    {
        try
        {
            var candidates = new List<string>();

            var parent = Directory.GetParent(fiveMAppPath)?.FullName;
            if (!string.IsNullOrWhiteSpace(parent))
            {
                candidates.Add(Path.Combine(parent, "FiveM.exe"));
            }

            candidates.Add(Path.Combine(fiveMAppPath, "FiveM.exe"));

            var found = candidates.FirstOrDefault(File.Exists);
            if (found is not null)
            {
                return found;
            }

            if (!string.IsNullOrWhiteSpace(parent))
            {
                return Directory.EnumerateFiles(parent, "FiveM*.exe").FirstOrDefault();
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Could not locate a FiveM executable: {ex.Message}");
        }

        return null;
    }

    /// Verifies the installer can actually write, without elevating anything.
    public bool HasWriteAccess(FiveMLocation location, out string message)
    {
        message = string.Empty;

        if (!location.IsValid)
        {
            message = "No valid game folder is selected.";
            return false;
        }

        var probeDirectory = Directory.Exists(location.PluginsPath)
            ? location.PluginsPath
            : location.AppPath;

        try
        {
            Directory.CreateDirectory(probeDirectory);
            var probe = Path.Combine(probeDirectory, $".bmtb-write-test-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0);
            }

            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            message = "Windows denied write access to this folder. Choose a game folder your account owns.";
            return false;
        }
        catch (IOException ex)
        {
            message = $"This folder could not be written to right now. {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            _log.Warn($"Write access probe failed: {ex.Message}");
            message = "This folder could not be written to.";
            return false;
        }
    }

    /// Walks up from the executable looking for TestData\FakeFiveM\FiveM.app.
    public static string? FindDeveloperFixture()
    {
        try
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);

            for (var depth = 0; depth < 8 && directory is not null; depth++)
            {
                var candidate = Path.Combine(directory.FullName, "TestData", "FakeFiveM", "FiveM.app");
                if (Directory.Exists(candidate))
                {
                    return PathSafety.Normalize(candidate);
                }

                directory = directory.Parent;
            }
        }
        catch
        {
            // The fixture is a developer convenience only.
        }

        return null;
    }
}
