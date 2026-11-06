using System.Text.Json;
using System.Text.RegularExpressions;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Read-only scan of every game install this PC knows about: each launcher's own
/// records, Windows' list of games it has seen, installed programs, and the usual
/// game folders on every drive. Nothing is written and every candidate folder still
/// has to pass FiveMDetectionService.Validate.
public sealed partial class GameLibraryService
{
    public const string OtherLauncher = "Other";

    /// Launchers shown in the summary line, in display order.
    internal static readonly string[] KnownLaunchers =
    {
        "FiveM", "Steam", "Epic", "GOG", "Xbox", "EA App", "Ubisoft", "Battle.net", "Rockstar",
        "Riot", "Amazon", "itch.io", "Heroic", "Legendary", "Humble", "Meta", "Wargaming", "Plarium"
    };

    private static readonly string[] IgnoredFolderNames =
    {
        "Steamworks Shared", "SteamVR", "Steam Controller Configs", "EasyAntiCheat", "BattlEye",
        "directx", "DirectXRedist", "Redist", "_Redist", "_CommonRedist", "CommonRedist", "Support",
        "Launcher", "Social Club", "Rockstar Games Launcher", "Rockstar Games Social Club",
        "Epic Games Launcher", "Engine", "redistributables", "Prereqs", "Battle.net", "Epic Games",
        "GameSave", "Shaders", "Riot Client", "EA app", "EA Desktop", "Origin", "Ubisoft Connect",
        "Ubisoft Game Launcher", "GOG Galaxy", "GOG GALAXY", "Amazon Games", "Wargaming.net Game Center",
        "Plarium Play", "PlariumPlay", "Steam", "Heroic", "itch", "Humble App", "Oculus", "Meta Quest Link",
        "Xbox", "Xbox App"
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

    /// Reading the machine touches the registry and every drive, so it runs off the UI thread.
    public Task<GameLibraryScan> ScanMachineAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default,
        bool fiveMOnly = false) =>
        Task.Run(() =>
        {
            progress?.Report("Reading game launchers...");
            return Scan(ReadMachineRoots(fiveMOnly), progress, cancellationToken, fiveMOnly);
        }, cancellationToken);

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
        var claimedFolders = new List<string>();
        var candidates = fiveMOnly
            ? EnumerateFiveMCandidate(roots, launchers)
            : EnumerateCandidates(roots, launchers);

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryAdd(candidate, games, claimedFolders, roots.SteamRoot);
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

    /// Several sources usually describe the same game (Steam's folder, and Windows'
    /// record of its bin\x64 exe). The first source to claim a folder wins, and any
    /// folder inside or around a claimed one is the same game.
    private void TryAdd(
        GameCandidate candidate, List<DiscoveredGame> games, List<string> claimedFolders, string? steamRoot)
    {
        if (string.IsNullOrWhiteSpace(candidate.Folder) || !Directory.Exists(candidate.Folder))
        {
            return;
        }

        string folder;
        try
        {
            folder = PathSafety.Normalize(candidate.Folder);
        }
        catch
        {
            return;
        }

        if (claimedFolders.Any(claimed => Overlaps(claimed, folder)))
        {
            return;
        }

        var location = _detection.Validate(
            folder, FiveMLocationSource.LauncherScan, candidate.DisplayName, candidate.Launcher);

        if (!location.IsValid)
        {
            if (candidate.SearchOneLevelDown)
            {
                foreach (var child in SafeDirectories(folder))
                {
                    if (!IsIgnoredFolder(Path.GetFileName(child)))
                    {
                        TryAdd(candidate with { Folder = child, SearchOneLevelDown = false }, games, claimedFolders,
                            steamRoot);
                    }
                }
            }

            return;
        }

        if (claimedFolders.Any(claimed => Overlaps(claimed, location.AppPath)))
        {
            return;
        }

        claimedFolders.Add(folder);
        if (!PathSafety.SamePath(folder, location.AppPath))
        {
            claimedFolders.Add(location.AppPath);
        }

        games.Add(new DiscoveredGame(location.DisplayName, candidate.Launcher, location.AppPath, location)
        {
            ArtworkPath = GameArtworkService.FindBanner(steamRoot, candidate.SteamAppId, location.LauncherPath)
        });
    }

    private static bool Overlaps(string left, string right) =>
        PathSafety.SamePath(left, right) || PathSafety.IsUnder(left, right) || PathSafety.IsUnder(right, left);

    public static string? ResolveLauncherExecutable(string launcherName, string? detectedPath = null)
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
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
            "Riot" => FirstExistingFile(
                FixedDrives().Select(drive => Combine(drive, "Riot Games", "Riot Client", "RiotClientServices.exe")).ToArray()),
            "Amazon" => FirstExistingFile(Combine(localAppData, "Amazon Games", "App", "Amazon Games.exe")),
            "itch.io" => FirstExistingFile(Combine(localAppData, "itch", "itch.exe")),
            "Heroic" => FirstExistingFile(
                Combine(localAppData, "Programs", "heroic", "Heroic.exe"),
                Combine(programFiles, "Heroic", "Heroic.exe")),
            "Humble" => FirstExistingFile(
                Combine(localAppData, "Programs", "Humble App", "Humble App.exe"),
                Combine(programFiles, "Humble App", "Humble App.exe")),
            "Meta" => FirstExistingFile(
                Combine(programFiles, "Oculus", "Support", "oculus-client", "OculusClient.exe")),
            "Wargaming" => FirstExistingFile(
                Combine(programData, "Wargaming.net", "GameCenter", "wgc.exe")),
            "Plarium" => FirstExistingFile(
                Combine(localAppData, "PlariumPlay", "PlariumPlay.exe")),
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

    private static IReadOnlyList<DetectedLauncher> DetectLaunchers(GameLibraryRoots roots) =>
        KnownLaunchers
            .Select(name =>
            {
                var path = LauncherFolder(roots, name);
                var found = DirectoryExists(path)
                            || HasLauncher(roots, name)
                            || roots.InstalledLaunchers.Contains(name, StringComparer.OrdinalIgnoreCase);
                return new DetectedLauncher(name, found, path);
            })
            .ToArray();

    private static string? LauncherFolder(GameLibraryRoots roots, string name) => name switch
    {
        "FiveM" => roots.FiveMAppPath,
        "Steam" => roots.SteamRoot,
        "Epic" => roots.EpicManifestsDirectory,
        "GOG" => roots.GogGamesDirectory,
        "Xbox" => roots.XboxGamesDirectories.FirstOrDefault(DirectoryExists),
        "EA App" => roots.EaGamesDirectory,
        "Rockstar" => roots.RockstarGamesDirectory,
        _ => null
    };

    private static IEnumerable<GameCandidate> EnumerateFiveMCandidate(
        GameLibraryRoots roots,
        IReadOnlyList<DetectedLauncher> launchers)
    {
        if (launchers.Any(l => l.Name == "FiveM" && l.Found) && !string.IsNullOrWhiteSpace(roots.FiveMAppPath))
        {
            yield return new GameCandidate("FiveM", roots.FiveMAppPath!, "FiveM");
        }
    }

    /// Most specific sources first: a launcher's own record names the game best.
    private static IEnumerable<GameCandidate> EnumerateCandidates(
        GameLibraryRoots roots,
        IReadOnlyList<DetectedLauncher> launchers) =>
        EnumerateFiveMCandidate(roots, launchers)
            .Concat(EnumerateSteam(roots.SteamRoot))
            .Concat(EnumerateEpic(roots.EpicManifestsDirectory))
            .Concat(EnumerateChildGames(roots.GogGamesDirectory, "GOG"))
            .Concat(EnumerateXbox(roots.XboxGamesDirectories))
            .Concat(EnumerateChildGames(roots.EaGamesDirectory, "EA App"))
            .Concat(EnumerateRockstar(roots.RockstarGamesDirectory))
            .Concat(roots.ExtraFolders)
            .Concat(EnumerateSteamShortcuts(roots.SteamRoot))
            .Concat(roots.GameParentFolders.SelectMany(parent => EnumerateChildGames(parent.Folder, parent.Launcher)))
            .Concat(EnumerateSearchFolders(roots.SearchFolders))
            .Concat(roots.OtherFolders);

    private static IEnumerable<GameCandidate> EnumerateSteam(string? steamRoot)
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

            var names = new Dictionary<string, (string Name, string AppId)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
                {
                    try
                    {
                        var (name, installDir) = ParseSteamManifest(File.ReadAllText(manifest));
                        if (!string.IsNullOrWhiteSpace(installDir) && !string.IsNullOrWhiteSpace(name))
                        {
                            names[installDir!] = (name!, Path.GetFileNameWithoutExtension(manifest)["appmanifest_".Length..]);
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

            foreach (var folder in SafeDirectories(Path.Combine(steamApps, "common")))
            {
                var folderName = Path.GetFileName(folder);
                if (IsIgnoredFolder(folderName))
                {
                    continue;
                }

                yield return names.TryGetValue(folderName, out var app)
                    ? new GameCandidate("Steam", folder, app.Name, SteamAppId: app.AppId)
                    : new GameCandidate("Steam", folder, folderName);
            }
        }
    }

    /// Games the user added to Steam with "Add a Non-Steam Game".
    private static IEnumerable<GameCandidate> EnumerateSteamShortcuts(string? steamRoot)
    {
        foreach (var user in SafeDirectories(Combine(steamRoot, "userdata")))
        {
            var file = Path.Combine(user, "config", "shortcuts.vdf");
            if (!File.Exists(file))
            {
                continue;
            }

            IReadOnlyList<(string Name, string Exe)> shortcuts;
            try
            {
                shortcuts = ParseSteamShortcuts(File.ReadAllBytes(file));
            }
            catch
            {
                continue;
            }

            foreach (var (name, exe) in shortcuts)
            {
                var folder = TryDirectoryOf(exe);
                if (folder is not null)
                {
                    yield return new GameCandidate("Steam", folder, name);
                }
            }
        }
    }

    private static IEnumerable<GameCandidate> EnumerateEpic(string? manifests)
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

            yield return new GameCandidate("Epic", folder, displayName);
        }
    }

    /// Xbox app and Game Pass installs. Each package's MicrosoftGame.config names the
    /// real game executable; DLC packages have none and are skipped. Anything else
    /// someone installed into the same folder is still listed if it looks like a game.
    private static IEnumerable<GameCandidate> EnumerateXbox(IReadOnlyList<string> xboxRoots)
    {
        foreach (var root in xboxRoots)
        {
            foreach (var folder in SafeDirectories(root))
            {
                var name = Path.GetFileName(folder);
                if (IsIgnoredFolder(name))
                {
                    continue;
                }

                var content = Path.Combine(folder, "Content");
                var config = Path.Combine(content, "MicrosoftGame.config");

                if (File.Exists(config))
                {
                    string xml;
                    try
                    {
                        xml = File.ReadAllText(config);
                    }
                    catch
                    {
                        continue;
                    }

                    if (TryReadXboxGameConfig(xml, out var displayName, out var executable))
                    {
                        var exeFolder = TryDirectoryOf(Path.Combine(content, executable));
                        yield return new GameCandidate("Xbox", exeFolder ?? content, displayName ?? name);
                    }

                    continue;
                }

                if (LooksLikeGame(folder))
                {
                    yield return new GameCandidate(OtherLauncher, folder, name, SearchOneLevelDown: true);
                }
            }
        }
    }

    private static IEnumerable<GameCandidate> EnumerateRockstar(string? root)
    {
        foreach (var folder in SafeDirectories(root))
        {
            var name = Path.GetFileName(folder);
            if (!IsIgnoredFolder(name))
            {
                yield return new GameCandidate("Rockstar", folder, name);
            }
        }
    }

    private static IEnumerable<GameCandidate> EnumerateChildGames(string? root, string launcher)
    {
        foreach (var folder in SafeDirectories(root))
        {
            var name = Path.GetFileName(folder);
            if (!IsIgnoredFolder(name))
            {
                yield return new GameCandidate(launcher, folder, name, SearchOneLevelDown: true);
            }
        }
    }

    /// Program Files and similar hold far more than games, so a folder there is only
    /// listed when it carries a game engine or game SDK file. A vendor folder such as
    /// "Program Files\Rockstar Games" is searched one level down.
    private static IEnumerable<GameCandidate> EnumerateSearchFolders(IReadOnlyList<string> searchFolders)
    {
        foreach (var root in searchFolders)
        {
            foreach (var folder in SafeDirectories(root))
            {
                var name = Path.GetFileName(folder);
                if (IsIgnoredFolder(name) || IsSystemFolder(name))
                {
                    continue;
                }

                if (LooksLikeGame(folder))
                {
                    yield return new GameCandidate(OtherLauncher, folder, name);
                    continue;
                }

                foreach (var child in SafeDirectories(folder))
                {
                    var childName = Path.GetFileName(child);
                    if (!IsIgnoredFolder(childName) && LooksLikeGame(child))
                    {
                        yield return new GameCandidate(OtherLauncher, child, childName);
                    }
                }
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

    private static bool HasLauncher(GameLibraryRoots roots, string name) =>
        roots.ExtraFolders.Any(folder => folder.Launcher.Equals(name, StringComparison.OrdinalIgnoreCase))
        || roots.GameParentFolders.Any(folder =>
            folder.Launcher.Equals(name, StringComparison.OrdinalIgnoreCase) && DirectoryExists(folder.Folder));

    internal static bool IsIgnoredFolder(string name) =>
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

    private static string? FirstExisting(params string?[] paths) =>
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

    /// The folder of an executable path that may be quoted or carry arguments.
    private static string? TryDirectoryOf(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        var path = exePath.Trim();
        if (path.StartsWith('"'))
        {
            var end = path.IndexOf('"', 1);
            path = end > 1 ? path[1..end] : path.Trim('"');
        }

        var comma = path.LastIndexOf(',');
        if (comma > 0 && !File.Exists(path))
        {
            path = path[..comma];
        }

        try
        {
            path = path.Replace('/', Path.DirectorySeparatorChar);
            return File.Exists(path) ? Path.GetDirectoryName(Path.GetFullPath(path)) : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool DirectoryExists(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    private static string UnescapeVdf(string value) => value.Replace(@"\\", @"\");
}
