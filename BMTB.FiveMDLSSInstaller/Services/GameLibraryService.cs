using System.Text.Json;
using System.Text.RegularExpressions;
using BMTB.FiveMDLSSInstaller.Models;
using Microsoft.Win32;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Read-only scan of the launchers installed on this PC. Nothing is written and
/// every candidate folder still has to pass FiveMDetectionService.Validate.
public sealed class GameLibraryService
{
    private static readonly string[] IgnoredFolderNames =
    {
        "Steamworks Shared", "SteamVR", "Steam Controller Configs", "EasyAntiCheat", "BattlEye",
        "directx", "DirectXRedist", "Redist", "Support", "Launcher", "Social Club",
        "Rockstar Games Launcher", "Epic Games Launcher", "Engine", "redistributables", "Prereqs",
        "Battle.net", "Epic Games"
    };

    private static readonly Regex SteamPathRegex =
        new("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AcfNameRegex =
        new("\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AcfInstallDirRegex =
        new("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly LoggingService _log;
    private readonly FiveMDetectionService _detection;

    public GameLibraryService(LoggingService log, FiveMDetectionService detection)
    {
        _log = log;
        _detection = detection;
    }

    public Task<GameLibraryScan> ScanMachineAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default,
        bool fiveMOnly = false) =>
        ScanAsync(ReadMachineRoots(), progress, cancellationToken, fiveMOnly);

    public Task<GameLibraryScan> ScanAsync(
        GameLibraryRoots roots,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default,
        bool fiveMOnly = false) =>
        Task.Run(() => Scan(roots, progress, cancellationToken, fiveMOnly), cancellationToken);

    public GameLibraryScan Scan(
        GameLibraryRoots roots,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default,
        bool fiveMOnly = false)
    {
        progress?.Report("Reading game launchers...");
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<DetectedLauncher> launchers = DetectLaunchers(roots);
        if (fiveMOnly)
        {
            launchers = launchers.Where(item => item.Name == "FiveM").ToArray();
        }

        _log.Info("Launchers found: " + string.Join(", ", launchers.Where(l => l.Found).Select(l => l.Name)));

        progress?.Report("Reading game files...");
        cancellationToken.ThrowIfCancellationRequested();

        var games = new List<DiscoveredGame>();
        var candidates = fiveMOnly
            ? EnumerateFiveMCandidate(roots, launchers)
            : EnumerateCandidates(roots, launchers);

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(candidate.Folder) || !Directory.Exists(candidate.Folder))
            {
                continue;
            }

            var location = _detection.Validate(
                candidate.Folder, FiveMLocationSource.LauncherScan, candidate.DisplayName, candidate.Launcher);

            if (location.IsValid
                && !games.Any(existing => PathSafety.SamePath(existing.Location.AppPath, location.AppPath)))
            {
                games.Add(new DiscoveredGame(location.DisplayName, candidate.Launcher, location.AppPath, location));
            }
        }

        games.Sort((left, right) =>
        {
            if (left.Location.Kind == GameKind.FiveM && right.Location.Kind != GameKind.FiveM)
            {
                return -1;
            }

            if (right.Location.Kind == GameKind.FiveM && left.Location.Kind != GameKind.FiveM)
            {
                return 1;
            }

            return string.Compare(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase);
        });

        _log.Info($"Launcher scan found {games.Count} game install(s).");
        return new GameLibraryScan(launchers, games);
    }

    public static string? ResolveLauncherExecutable(string launcherName, string? detectedPath = null)
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var parent = TryParent(detectedPath);

        return launcherName switch
        {
            "Steam" => FirstExistingFile(
                Combine(detectedPath, "steam.exe"),
                Combine(programFilesX86, "Steam", "steam.exe"),
                Combine(programFiles, "Steam", "steam.exe")),
            "Epic" => FirstExistingFile(
                Combine(programFilesX86, "Epic Games", "Launcher", "Portal", "Binaries", "Win32", "EpicGamesLauncher.exe"),
                Combine(programFilesX86, "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"),
                Combine(programFiles, "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"),
                Combine(programFiles, "Epic Games", "Launcher", "Portal", "Binaries", "Win32", "EpicGamesLauncher.exe")),
            "FiveM" => FirstExistingFile(
                Combine(parent, "FiveM.exe"),
                Combine(detectedPath, "FiveM.exe"),
                Combine(localAppData, "FiveM", "FiveM.exe")),
            "GOG" => FirstExistingFile(
                Combine(programFilesX86, "GOG Galaxy", "GalaxyClient.exe"),
                Combine(programFiles, "GOG Galaxy", "GalaxyClient.exe")),
            "EA App" => FirstExistingFile(
                Combine(programFiles, "Electronic Arts", "EA Desktop", "EA Desktop", "EADesktop.exe"),
                Combine(programFilesX86, "Electronic Arts", "EA Desktop", "EA Desktop", "EADesktop.exe"),
                Combine(localAppData, "Electronic Arts", "EA Desktop", "EA Desktop", "EADesktop.exe")),
            "Ubisoft" => FirstExistingFile(
                Combine(programFilesX86, "Ubisoft", "Ubisoft Game Launcher", "UbisoftConnect.exe"),
                Combine(programFilesX86, "Ubisoft", "Ubisoft Game Launcher", "upc.exe"),
                Combine(programFiles, "Ubisoft", "Ubisoft Game Launcher", "UbisoftConnect.exe")),
            "Battle.net" => FirstExistingFile(
                Combine(programFilesX86, "Battle.net", "Battle.net.exe"),
                Combine(programFiles, "Battle.net", "Battle.net.exe"),
                Combine(programFilesX86, "Battle.net", "Battle.net Launcher.exe")),
            "Rockstar" => FirstExistingFile(
                Combine(detectedPath, "Launcher", "Launcher.exe"),
                Combine(programFiles, "Rockstar Games", "Launcher", "Launcher.exe"),
                Combine(programFilesX86, "Rockstar Games", "Launcher", "Launcher.exe")),
            "Xbox" => FirstExistingFile(Combine(programFilesX86, "Xbox App", "XboxApp.exe")),
            _ => null
        };
    }

    public static IReadOnlyList<string> ParseSteamLibraryRoots(string steamRoot, string? libraryFoldersVdf)
    {
        var roots = new List<string>();
        AddIfExists(roots, steamRoot);

        if (string.IsNullOrWhiteSpace(libraryFoldersVdf))
        {
            return roots;
        }

        foreach (Match match in SteamPathRegex.Matches(libraryFoldersVdf))
        {
            AddIfExists(roots, UnescapeVdf(match.Groups[1].Value));
        }

        return roots;
    }

    public static (string? Name, string? InstallDir) ParseSteamManifest(string acfText)
    {
        var name = AcfNameRegex.Match(acfText).Groups[1].Value;
        var installDir = AcfInstallDirRegex.Match(acfText).Groups[1].Value;

        return (string.IsNullOrWhiteSpace(name) ? null : name,
            string.IsNullOrWhiteSpace(installDir) ? null : installDir);
    }

    public static bool TryReadEpicManifest(
        string json,
        out string displayName,
        out string installLocation,
        out string? launchExecutable)
    {
        displayName = string.Empty;
        installLocation = string.Empty;
        launchExecutable = null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.TryGetProperty("bIsIncompleteInstall", out var incomplete)
                && incomplete.ValueKind == JsonValueKind.True)
            {
                return false;
            }

            displayName = root.TryGetProperty("DisplayName", out var name) ? name.GetString() ?? "" : "";
            installLocation = root.TryGetProperty("InstallLocation", out var location) ? location.GetString() ?? "" : "";
            launchExecutable = root.TryGetProperty("LaunchExecutable", out var exe) ? exe.GetString() : null;

            if (string.IsNullOrWhiteSpace(installLocation) || !Directory.Exists(installLocation))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = Path.GetFileName(installLocation);
            }

            if (displayName.StartsWith("Unreal Engine", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return !IsIgnoredFolder(displayName);
        }
        catch
        {
            return false;
        }
    }

    internal static GameLibraryRoots ReadMachineRoots()
    {
        var steam = ReadRegistryString(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                    ?? ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
                    ?? ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");

        var extras = new List<(string Launcher, string Folder, string? DisplayName)>();
        extras.AddRange(ReadUbisoftInstalls());
        extras.AddRange(ReadGogRegistryGames());
        extras.AddRange(ReadUninstallGames("Blizzard", "Battle.net"));
        extras.AddRange(ReadUninstallGames("Electronic Arts", "EA App"));

        extras = extras
            .Where(folder => !string.IsNullOrWhiteSpace(folder.Folder))
            .GroupBy(folder => PathSafety.Normalize(folder.Folder), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        return new GameLibraryRoots
        {
            SteamRoot = ExistingDirectory(steam),
            EpicManifestsDirectory = ExistingDirectory(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests")),
            FiveMAppPath = ExistingDirectory(AppPaths.DefaultFiveMAppPath),
            GogGamesDirectory = FirstExisting(
                Path.Combine(programFilesX86, "GOG Galaxy", "Games"),
                Path.Combine(programFiles, "GOG Galaxy", "Games")),
            XboxGamesDirectory = ExistingDirectory(@"C:\XboxGames"),
            RockstarGamesDirectory = FirstExisting(
                Path.Combine(programFiles, "Rockstar Games"),
                Path.Combine(programFilesX86, "Rockstar Games")),
            EaGamesDirectory = FirstExisting(
                Path.Combine(programFiles, "EA Games"),
                Path.Combine(programFilesX86, "EA Games")),
            ExtraFolders = extras
        };
    }

    private static IReadOnlyList<DetectedLauncher> DetectLaunchers(GameLibraryRoots roots) => new[]
    {
        new DetectedLauncher("FiveM", DirectoryExists(roots.FiveMAppPath), roots.FiveMAppPath),
        new DetectedLauncher("Steam", DirectoryExists(roots.SteamRoot), roots.SteamRoot),
        new DetectedLauncher("Epic", DirectoryExists(roots.EpicManifestsDirectory), roots.EpicManifestsDirectory),
        new DetectedLauncher("GOG", DirectoryExists(roots.GogGamesDirectory) || HasLauncher(roots, "GOG"), roots.GogGamesDirectory),
        new DetectedLauncher("Xbox", DirectoryExists(roots.XboxGamesDirectory), roots.XboxGamesDirectory),
        new DetectedLauncher("EA App", DirectoryExists(roots.EaGamesDirectory) || HasLauncher(roots, "EA App"), roots.EaGamesDirectory),
        new DetectedLauncher("Ubisoft", HasLauncher(roots, "Ubisoft"), null),
        new DetectedLauncher("Battle.net", HasLauncher(roots, "Battle.net"), null),
        new DetectedLauncher("Rockstar", DirectoryExists(roots.RockstarGamesDirectory), roots.RockstarGamesDirectory)
    };

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> EnumerateFiveMCandidate(
        GameLibraryRoots roots,
        IReadOnlyList<DetectedLauncher> launchers)
    {
        if (launchers.Any(l => l.Name == "FiveM" && l.Found) && !string.IsNullOrWhiteSpace(roots.FiveMAppPath))
        {
            yield return ("FiveM", roots.FiveMAppPath!, "FiveM");
        }
    }

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> EnumerateCandidates(
        GameLibraryRoots roots,
        IReadOnlyList<DetectedLauncher> launchers) =>
        EnumerateFiveMCandidate(roots, launchers)
            .Concat(EnumerateSteam(roots.SteamRoot))
            .Concat(EnumerateEpic(roots.EpicManifestsDirectory))
            .Concat(EnumerateChildGames(roots.GogGamesDirectory, "GOG"))
            .Concat(EnumerateXbox(roots.XboxGamesDirectory))
            .Concat(EnumerateChildGames(roots.EaGamesDirectory, "EA App"))
            .Concat(EnumerateRockstar(roots.RockstarGamesDirectory))
            .Concat(roots.ExtraFolders);

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> EnumerateSteam(string? steamRoot)
    {
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
        {
            yield break;
        }

        string? libraryFolders = null;
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            try
            {
                libraryFolders = File.ReadAllText(vdf);
            }
            catch
            {
                // Fall back to the main Steam library only.
            }
        }

        foreach (var library in ParseSteamLibraryRoots(steamRoot, libraryFolders))
        {
            var steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps))
            {
                continue;
            }

            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
                {
                    try
                    {
                        var (name, installDir) = ParseSteamManifest(File.ReadAllText(manifest));
                        if (!string.IsNullOrWhiteSpace(installDir) && !string.IsNullOrWhiteSpace(name))
                        {
                            names[installDir!] = name!;
                        }
                    }
                    catch
                    {
                        // One unreadable manifest should not hide the rest.
                    }
                }
            }
            catch
            {
                // Folder names are still usable as display names.
            }

            var common = Path.Combine(steamApps, "common");
            if (!Directory.Exists(common))
            {
                continue;
            }

            IEnumerable<string> folders;
            try
            {
                folders = Directory.EnumerateDirectories(common).ToArray();
            }
            catch
            {
                continue;
            }

            foreach (var folder in folders)
            {
                var folderName = Path.GetFileName(folder);
                if (IsIgnoredFolder(folderName))
                {
                    continue;
                }

                names.TryGetValue(folderName, out var displayName);
                yield return ("Steam", folder, displayName ?? folderName);
            }
        }
    }

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> EnumerateEpic(string? manifests)
    {
        if (string.IsNullOrWhiteSpace(manifests) || !Directory.Exists(manifests))
        {
            yield break;
        }

        IEnumerable<string> items;
        try
        {
            items = Directory.EnumerateFiles(manifests, "*.item").ToArray();
        }
        catch
        {
            yield break;
        }

        foreach (var item in items)
        {
            string json;
            try
            {
                json = File.ReadAllText(item);
            }
            catch
            {
                continue;
            }

            if (!TryReadEpicManifest(json, out var displayName, out var installLocation, out var launchExecutable))
            {
                continue;
            }

            var folder = installLocation;
            if (!string.IsNullOrWhiteSpace(launchExecutable))
            {
                var exe = Path.IsPathRooted(launchExecutable)
                    ? launchExecutable
                    : Path.Combine(installLocation, launchExecutable);

                if (File.Exists(exe))
                {
                    folder = Path.GetDirectoryName(exe) ?? installLocation;
                }
            }

            yield return ("Epic", folder, displayName);
        }
    }

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> EnumerateXbox(string? xboxRoot)
    {
        foreach (var folder in SafeDirectories(xboxRoot))
        {
            if (IsIgnoredFolder(Path.GetFileName(folder)))
            {
                continue;
            }

            var content = Path.Combine(folder, "Content");
            yield return ("Xbox", Directory.Exists(content) ? content : folder, Path.GetFileName(folder));
        }
    }

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> EnumerateRockstar(string? root)
    {
        foreach (var folder in SafeDirectories(root))
        {
            var name = Path.GetFileName(folder);
            if (!IsIgnoredFolder(name) && !name.Equals("Launcher", StringComparison.OrdinalIgnoreCase))
            {
                yield return ("Rockstar", folder, name);
            }
        }
    }

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> EnumerateChildGames(
        string? root,
        string launcher)
    {
        foreach (var folder in SafeDirectories(root))
        {
            var name = Path.GetFileName(folder);
            if (!IsIgnoredFolder(name))
            {
                yield return (launcher, folder, name);
            }
        }
    }

    private static IReadOnlyList<string> SafeDirectories(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return Array.Empty<string>();
        }

        try
        {
            return Directory.EnumerateDirectories(root).ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> ReadUbisoftInstalls()
    {
        var results = new List<(string, string, string?)>();

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var installs = baseKey.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs")
                                     ?? baseKey.OpenSubKey(@"SOFTWARE\Ubisoft\Launcher\Installs");
                if (installs is null)
                {
                    continue;
                }

                foreach (var name in installs.GetSubKeyNames())
                {
                    using var game = installs.OpenSubKey(name);
                    if (game?.GetValue("InstallDir") is string folder
                        && !string.IsNullOrWhiteSpace(folder)
                        && Directory.Exists(folder))
                    {
                        results.Add(("Ubisoft", folder, Path.GetFileName(folder.TrimEnd('\\'))));
                    }
                }
            }
            catch
            {
                // Registry access is best effort.
            }
        }

        return results;
    }

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> ReadGogRegistryGames()
    {
        var results = new List<(string, string, string?)>();

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var games = baseKey.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games")
                                  ?? baseKey.OpenSubKey(@"SOFTWARE\GOG.com\Games");
                if (games is null)
                {
                    continue;
                }

                foreach (var name in games.GetSubKeyNames())
                {
                    using var game = games.OpenSubKey(name);
                    var folder = game?.GetValue("PATH") as string ?? game?.GetValue("path") as string;
                    var display = game?.GetValue("GAMENAME") as string ?? game?.GetValue("gameName") as string;

                    if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                    {
                        results.Add(("GOG", folder, display));
                    }
                }
            }
            catch
            {
                // Registry access is best effort.
            }
        }

        return results;
    }

    private static IEnumerable<(string Launcher, string Folder, string? DisplayName)> ReadUninstallGames(
        string publisherContains,
        string launcherName)
    {
        var results = new List<(string, string, string?)>();
        var paths = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);

                foreach (var path in paths)
                {
                    using var uninstall = baseKey.OpenSubKey(path);
                    if (uninstall is null)
                    {
                        continue;
                    }

                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        using var key = uninstall.OpenSubKey(name);
                        var publisher = key?.GetValue("Publisher") as string ?? string.Empty;
                        if (key is null
                            || publisher.IndexOf(publisherContains, StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }

                        var folder = key.GetValue("InstallLocation") as string;
                        var display = key.GetValue("DisplayName") as string;

                        if (!string.IsNullOrWhiteSpace(folder)
                            && Directory.Exists(folder)
                            && !IsIgnoredFolder(display ?? folder))
                        {
                            results.Add((launcherName, folder, display));
                        }
                    }
                }
            }
            catch
            {
                // Registry access is best effort.
            }
        }

        return results;
    }

    private static bool HasLauncher(GameLibraryRoots roots, string name) =>
        roots.ExtraFolders.Any(folder => folder.Launcher.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool IsIgnoredFolder(string name) =>
        IgnoredFolderNames.Any(ignored => name.Equals(ignored, StringComparison.OrdinalIgnoreCase))
        || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Steam Linux", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("UE_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Unreal Engine", StringComparison.OrdinalIgnoreCase);

    private static void AddIfExists(List<string> roots, string? path)
    {
        var existing = ExistingDirectory(path);
        if (existing is not null && !roots.Any(root => PathSafety.SamePath(root, existing)))
        {
            roots.Add(existing);
        }
    }

    private static string? ExistingDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var normalized = PathSafety.Normalize(path.Replace('/', Path.DirectorySeparatorChar));
            return Directory.Exists(normalized) ? normalized : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? FirstExisting(params string[] paths) =>
        paths.Select(ExistingDirectory).FirstOrDefault(path => path is not null);

    private static string? FirstExistingFile(params string?[] paths)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            try
            {
                if (File.Exists(path))
                {
                    return PathSafety.Normalize(path);
                }
            }
            catch
            {
                // Try the next candidate.
            }
        }

        return null;
    }

    private static string? Combine(string? root, params string[] parts)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        try
        {
            return Path.Combine(new[] { root }.Concat(parts).ToArray());
        }
        catch
        {
            return null;
        }
    }

    private static string? TryParent(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Directory.GetParent(path)?.FullName;
        }
        catch
        {
            return null;
        }
    }

    private static bool DirectoryExists(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    private static string UnescapeVdf(string value) => value.Replace(@"\\", @"\");

    private static string? ReadRegistryString(RegistryHive hive, string keyPath, string valueName)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(keyPath);
            return key?.GetValue(valueName) is string value && !string.IsNullOrWhiteSpace(value) ? value : null;
        }
        catch
        {
            return null;
        }
    }
}
