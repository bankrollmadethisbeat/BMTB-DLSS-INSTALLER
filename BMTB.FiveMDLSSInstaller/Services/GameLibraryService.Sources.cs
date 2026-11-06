using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BMTB.FiveMDLSSInstaller.Models;
using Microsoft.Win32;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Where each launcher records its installs on this machine, and the file formats
/// those records use. Every reader is best effort: a missing or unreadable source
/// just contributes nothing.
public sealed partial class GameLibraryService
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// Files that only games ship: engine runtimes, store SDKs, upscalers, anti-cheat.
    private static readonly HashSet<string> GameMarkerFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "UnityPlayer.dll", "GameAssembly.dll",
        "steam_api64.dll", "steam_api.dll", "EOSSDK-Win64-Shipping.dll", "EOSSDK-Win32-Shipping.dll",
        "galaxy64.dll", "Galaxy.dll", "uplay_r1_loader64.dll", "upc_r2_loader64.dll", "uplay_r164.dll",
        "discord_game_sdk.dll", "openvr_api.dll",
        "nvngx_dlss.dll", "nvngx_dlssg.dll", "nvngx_dlssd.dll", "sl.interposer.dll", "libxess.dll",
        "amd_fidelityfx_dx12.dll", "amd_fidelityfx_vk.dll", "ffx_fsr2_api_x64.dll",
        "bink2w64.dll", "binkw64.dll", "bink2w32.dll", "binkw32.dll",
        "fmod.dll", "fmod64.dll", "fmodstudio.dll", "fmodstudio64.dll", "AkSoundEngine.dll",
        "PhysX3_x64.dll", "PhysX_64.dll", "PhysXLoader.dll", "GFSDK_Aftermath_Lib.x64.dll",
        "data.win"
    };

    private static readonly string[] GameMarkerFolders = { "EasyAntiCheat", "EasyAntiCheat_EOS", "BattlEye", "MonoBleedingEdge" };

    private static readonly string[] GameProbeSubfolders =
    {
        "bin", @"bin\x64", @"bin\Win64", "Bin64", @"Binaries\Win64", @"Binaries\Retail",
        "x64", "Win64", "Game", @"Game\Bin", "_retail_", "live"
    };

    private static readonly string[] SystemFolderPrefixes =
    {
        "Microsoft", "Windows", "Common Files", "Reference Assemblies", "dotnet", "ModifiableWindowsApps",
        "NVIDIA", "AMD", "ATI", "Intel", "Internet Explorer", "MSBuild", "IIS", "PackageManagement",
        "Uninstall Information", "Realtek", "Git", "nodejs", "Python", "Java", "Docker", "PowerShell",
        "VideoLAN", "Mozilla", "Google", "Adobe"
    };

    /// Default folder names, at the root of any drive, whose sub-folders are games.
    private static readonly (string Folder, string Launcher)[] DriveGameFolders =
    {
        ("Games", OtherLauncher), ("Game", OtherLauncher), ("GOG Games", "GOG"), ("EA Games", "EA App"),
        ("Origin Games", "EA App"), ("Epic Games", "Epic"), ("Rockstar Games", "Rockstar"),
        ("Ubisoft Games", "Ubisoft"), ("Riot Games", "Riot"), (@"Amazon Games\Library", "Amazon")
    };

    /// Uninstall entries from these publishers are their launcher's games.
    private static readonly (string Publisher, string Launcher)[] LauncherPublishers =
    {
        ("Blizzard", "Battle.net"), ("Electronic Arts", "EA App"), ("Riot Games", "Riot"),
        ("Wargaming", "Wargaming"), ("Plarium", "Plarium"), ("GOG.com", "GOG")
    };

    private static readonly string[] ExeFolderNames =
    {
        "bin", "binaries", "win64", "win32", "x64", "x86", "retail", "_retail_", "game", "bin64", "content", "live"
    };

    private static readonly Regex SteamShortcutRegex = new(
        "\\x01appname\\x00(?<name>[^\\x00]*)\\x00\\x01exe\\x00(?<exe>[^\\x00]*)\\x00",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex RiotInstallPathRegex = new(
        "^\\s*product_install_full_path:\\s*\"?(?<path>[^\"\\r\\n]+?)\"?\\s*$",
        RegexOptions.Multiline | RegexOptions.Compiled);

    internal static GameLibraryRoots ReadMachineRoots(bool fiveMOnly = false)
    {
        var fiveM = ExistingDirectory(AppPaths.DefaultFiveMAppPath);
        if (fiveMOnly)
        {
            return new GameLibraryRoots { FiveMAppPath = fiveM };
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var drives = FixedDrives();

        var steam = ReadRegistryString(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                    ?? ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
                    ?? ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");

        var xbox = drives.SelectMany(ReadGamingRoots)
            .Concat(drives.Select(drive => Path.Combine(drive, "XboxGames")))
            .Select(ExistingDirectory)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var extras = new List<GameCandidate>();
        var others = new List<GameCandidate>();
        extras.AddRange(ReadUbisoftInstalls());
        extras.AddRange(ReadGogRegistryGames());
        extras.AddRange(ReadRegistryInstallDirs(@"SOFTWARE\WOW6432Node\Rockstar Games", "InstallFolder", "Rockstar"));
        extras.AddRange(ReadRegistryInstallDirs(@"SOFTWARE\WOW6432Node\EA Games", "Install Dir", "EA App"));
        extras.AddRange(ReadRegistryInstallDirs(@"SOFTWARE\WOW6432Node\Electronic Arts", "Install Dir", "EA App"));
        extras.AddRange(ReadRiotInstalls(Path.Combine(programData, "Riot Games", "Metadata")));
        extras.AddRange(ReadJsonInstalls(Path.Combine(profile, ".config", "legendary", "installed.json"), "Legendary", "install_path"));
        extras.AddRange(ReadJsonInstalls(Path.Combine(appData, "heroic", "legendaryConfig", "legendary", "installed.json"), "Heroic", "install_path"));
        extras.AddRange(ReadJsonInstalls(Path.Combine(appData, "heroic", "gog_store", "installed.json"), "Heroic", "install_path"));
        extras.AddRange(ReadJsonInstalls(Path.Combine(appData, "heroic", "nile_config", "nile", "installed.json"), "Heroic", "path"));
        extras.AddRange(ReadJsonInstalls(Path.Combine(appData, "heroic", "sideload_apps", "library.json"), "Heroic", "executable"));
        extras.AddRange(ReadJsonInstalls(Path.Combine(appData, "Humble App", "config.json"), "Humble", "filePath", "downloadFilePath"));
        ReadUninstallEntries(extras, others);
        others.AddRange(ReadWindowsGameList());

        var parents = new List<(string Launcher, string Folder)>();
        foreach (var drive in drives)
        {
            foreach (var (folder, launcher) in DriveGameFolders)
            {
                parents.Add((launcher, Path.Combine(drive, folder)));
            }
        }

        parents.Add(("itch.io", Path.Combine(appData, "itch", "apps")));
        parents.Add(("Ubisoft", Path.Combine(programFilesX86, "Ubisoft", "Ubisoft Game Launcher", "games")));
        parents.Add(("Xbox", Path.Combine(programFiles, "ModifiableWindowsApps")));
        parents.Add(("Meta", Path.Combine(programFiles, "Oculus", "Software", "Software")));
        parents.AddRange(ReadOculusLibraries().Select(folder => ("Meta", folder)));

        return new GameLibraryRoots
        {
            SteamRoot = ExistingDirectory(steam),
            EpicManifestsDirectory = ExistingDirectory(Path.Combine(
                programData, "Epic", "EpicGamesLauncher", "Data", "Manifests")),
            FiveMAppPath = fiveM,
            GogGamesDirectory = FirstExisting(
                Path.Combine(programFilesX86, "GOG Galaxy", "Games"),
                Path.Combine(programFiles, "GOG Galaxy", "Games")),
            XboxGamesDirectories = xbox,
            RockstarGamesDirectory = FirstExisting(
                Path.Combine(programFiles, "Rockstar Games"),
                Path.Combine(programFilesX86, "Rockstar Games")),
            EaGamesDirectory = FirstExisting(
                Path.Combine(programFiles, "EA Games"),
                Path.Combine(programFilesX86, "EA Games")),
            ExtraFolders = Distinct(extras),
            GameParentFolders = parents
                .Where(parent => Directory.Exists(parent.Folder)
                                 && !xbox.Any(root => PathSafety.SamePath(root, parent.Folder)))
                .GroupBy(parent => PathSafety.Normalize(parent.Folder), StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToArray(),
            SearchFolders = new[] { programFiles, programFilesX86 }
                .Select(ExistingDirectory)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            OtherFolders = Distinct(others),
            InstalledLaunchers = KnownLaunchers.Where(name => ResolveLauncherExecutable(name) is not null).ToArray()
        };
    }

    // ------------------------------------------------------------ file formats

    /// A drive's .GamingRoot lists where the Xbox app installs games on that drive:
    /// "RGBX", a UInt32 count, then that many NUL-terminated UTF-16 paths relative to the drive.
    public static IReadOnlyList<string> ParseGamingRoot(byte[] data, string driveRoot)
    {
        var folders = new List<string>();
        if (data.Length < 8 || data[0] != 'R' || data[1] != 'G' || data[2] != 'B' || data[3] != 'X')
        {
            return folders;
        }

        var count = BitConverter.ToUInt32(data, 4);
        var text = Encoding.Unicode.GetString(data, 8, (data.Length - 8) & ~1);

        foreach (var relative in text.Split('\0', StringSplitOptions.RemoveEmptyEntries).Take((int)Math.Min(count, 64)))
        {
            try
            {
                folders.Add(Path.IsPathRooted(relative) ? relative : Path.Combine(driveRoot, relative.TrimStart('\\')));
            }
            catch
            {
                // Skip a malformed entry.
            }
        }

        return folders;
    }

    /// Reads an Xbox package's MicrosoftGame.config. DLC packages declare no executable.
    public static bool TryReadXboxGameConfig(string xml, out string? displayName, out string executable)
    {
        displayName = null;
        executable = string.Empty;

        try
        {
            var document = XDocument.Parse(xml);
            var exe = document.Descendants()
                .Where(element => element.Name.LocalName == "Executable")
                .Select(element => new
                {
                    Name = (string?)element.Attribute("Name"),
                    Display = (string?)element.Attribute("OverrideDisplayName"),
                    Family = (string?)element.Attribute("TargetDeviceFamily")
                })
                .Where(item => !string.IsNullOrWhiteSpace(item.Name))
                .OrderByDescending(item => string.Equals(item.Family, "PC", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

            if (exe is null)
            {
                return false;
            }

            executable = exe.Name!.Replace('/', '\\');
            displayName = !string.IsNullOrWhiteSpace(exe.Display)
                ? exe.Display
                : document.Descendants()
                    .Where(element => element.Name.LocalName == "ShellVisuals")
                    .Select(element => (string?)element.Attribute("DefaultDisplayName"))
                    .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name) && !name.StartsWith("ms-resource:"));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// Steam's binary shortcuts.vdf: each entry stores AppName then Exe as
    /// \x01key\x00value\x00 pairs. The key casing changed between Steam versions.
    public static IReadOnlyList<(string Name, string Exe)> ParseSteamShortcuts(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data);
        return SteamShortcutRegex.Matches(text)
            .Select(match => (match.Groups["name"].Value.Trim(), match.Groups["exe"].Value.Trim()))
            .Where(item => item.Item2.Length > 0)
            .ToArray();
    }

    /// Riot keeps one product_settings.yaml per installed game.
    public static string? ParseRiotInstallPath(string yaml)
    {
        var match = RiotInstallPathRegex.Match(yaml);
        return match.Success ? match.Groups["path"].Value.Trim().Replace('/', '\\') : null;
    }

    /// Launcher JSON files (Legendary, Heroic, Humble) differ in layout but each game
    /// is an object holding an install folder or executable under one of a few keys.
    /// A relative "executable" beside the folder narrows it to the exe's own folder.
    public static IReadOnlyList<(string Folder, string? Title)> ReadJsonInstallPaths(string json, params string[] pathKeys)
    {
        var results = new List<(string, string?)>();

        try
        {
            using var document = JsonDocument.Parse(json);
            Walk(document.RootElement, null);
        }
        catch
        {
            // Unreadable file: nothing from this launcher.
        }

        return results;

        void Walk(JsonElement element, string? inheritedTitle)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, inheritedTitle);
                }

                return;
            }

            if (element.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            var title = StringProperty(element, "title", "app_title", "gameName", "game_name", "name") ?? inheritedTitle;

            foreach (var key in pathKeys)
            {
                if (StringProperty(element, key) is not { } path)
                {
                    continue;
                }

                var folder = Path.IsPathRooted(path) && File.Exists(path) ? Path.GetDirectoryName(path) : path;
                if (StringProperty(element, "executable") is { } exe && !Path.IsPathRooted(exe) && folder is not null)
                {
                    var exeFolder = Path.GetDirectoryName(Path.Combine(folder, exe.Replace('/', '\\')));
                    if (Directory.Exists(exeFolder))
                    {
                        folder = exeFolder;
                    }
                }

                if (!string.IsNullOrWhiteSpace(folder) && Path.IsPathRooted(folder))
                {
                    results.Add((folder.Replace('/', '\\'), title));
                }

                break;
            }

            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    Walk(property.Value, title);
                }
            }
        }
    }

    /// True when the folder, or one of the usual executable sub-folders, holds a file
    /// that only games ship. Used where folders are not known to be games, such as
    /// Program Files and the list of installed programs.
    public static bool LooksLikeGame(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return false;
        }

        var probes = new List<string> { folder };
        probes.AddRange(GameProbeSubfolders.Select(sub => Path.Combine(folder, sub)));

        // Unreal Engine: <Game>\<Project>\Binaries\Win64.
        foreach (var child in SafeDirectories(folder).Take(40))
        {
            probes.Add(Path.Combine(child, "Binaries", "Win64"));
        }

        foreach (var probe in probes)
        {
            if (!Directory.Exists(probe))
            {
                continue;
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(probe))
                {
                    var name = Path.GetFileName(file);
                    if (GameMarkerFiles.Contains(name)
                        || name.EndsWith("-Shipping.exe", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".pck", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                if (GameMarkerFolders.Any(marker => Directory.Exists(Path.Combine(probe, marker))))
                {
                    return true;
                }
            }
            catch
            {
                // Unreadable folder: try the next one.
            }
        }

        return false;
    }

    private static bool IsSystemFolder(string name) =>
        SystemFolderPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// A readable title for a bare executable: its product name, or else the nearest
    /// folder that is not a generic "bin\x64"-style name.
    internal static string GuessGameName(string exePath)
    {
        try
        {
            var product = FileVersionInfo.GetVersionInfo(exePath).ProductName?.Trim();
            if (!string.IsNullOrWhiteSpace(product)
                && !product.Contains("Unreal Engine", StringComparison.OrdinalIgnoreCase)
                && !product.Contains("Unity", StringComparison.OrdinalIgnoreCase))
            {
                return product;
            }
        }
        catch
        {
            // Fall back to the folder name.
        }

        var directory = Path.GetDirectoryName(exePath);
        while (!string.IsNullOrWhiteSpace(directory))
        {
            var name = Path.GetFileName(directory);
            if (!string.IsNullOrWhiteSpace(name)
                && !ExeFolderNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                return name;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return Path.GetFileNameWithoutExtension(exePath);
    }

    // ------------------------------------------------------------ machine readers

    private static IReadOnlyList<string> FixedDrives()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady)
                .Select(drive => drive.RootDirectory.FullName)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> ReadGamingRoots(string drive)
    {
        try
        {
            var file = Path.Combine(drive, ".GamingRoot");
            return File.Exists(file) ? ParseGamingRoot(File.ReadAllBytes(file), drive) : Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<GameCandidate> ReadRiotInstalls(string metadataDirectory)
    {
        foreach (var product in SafeDirectories(metadataDirectory))
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(product, "*.product_settings.yaml");
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                string? path;
                try
                {
                    path = ParseRiotInstallPath(File.ReadAllText(file));
                }
                catch
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                {
                    continue;
                }

                var name = Path.GetFileName(path.TrimEnd('\\'));
                if (name is "live" or "pbe")
                {
                    name = Path.GetFileName(Path.GetDirectoryName(path.TrimEnd('\\')) ?? path);
                }

                if (!IsIgnoredFolder(name))
                {
                    yield return new GameCandidate("Riot", path, name, SearchOneLevelDown: true);
                }
            }
        }
    }

    private static IEnumerable<GameCandidate> ReadJsonInstalls(string file, string launcher, params string[] pathKeys)
    {
        if (!File.Exists(file))
        {
            return Array.Empty<GameCandidate>();
        }

        try
        {
            return ReadJsonInstallPaths(File.ReadAllText(file), pathKeys)
                .Select(item => new GameCandidate(launcher, item.Folder, item.Title))
                .ToArray();
        }
        catch
        {
            return Array.Empty<GameCandidate>();
        }
    }

    /// Every game Windows has seen launched (Game Bar's own list). Entries for games
    /// that have since been uninstalled point at missing files and are dropped.
    private static IEnumerable<GameCandidate> ReadWindowsGameList()
    {
        var results = new List<GameCandidate>();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        try
        {
            using var children = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            if (children is null)
            {
                return results;
            }

            foreach (var name in children.GetSubKeyNames())
            {
                using var child = children.OpenSubKey(name);
                if (child?.GetValue("MatchedExeFullPath") is not string exe
                    || !File.Exists(exe)
                    || PathSafety.IsUnder(windows, exe)
                    || exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var folder = Path.GetDirectoryName(exe);
                if (folder is not null)
                {
                    results.Add(new GameCandidate(OtherLauncher, folder, GuessGameName(exe)));
                }
            }
        }
        catch
        {
            // Registry access is best effort.
        }

        return results;
    }

    /// Installed programs. A known launcher publisher's entries are that launcher's
    /// games; anything else is only kept when its folder looks like a game.
    private static void ReadUninstallEntries(List<GameCandidate> launcherGames, List<GameCandidate> otherGames)
    {
        foreach (var (hive, view) in new[]
                 {
                     (RegistryHive.LocalMachine, RegistryView.Registry64),
                     (RegistryHive.LocalMachine, RegistryView.Registry32),
                     (RegistryHive.CurrentUser, RegistryView.Registry64)
                 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = baseKey.OpenSubKey(UninstallPath);
                if (uninstall is null)
                {
                    continue;
                }

                foreach (var keyName in uninstall.GetSubKeyNames())
                {
                    // Steam games are already read from Steam's own library files.
                    if (keyName.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    using var key = uninstall.OpenSubKey(keyName);
                    if (key is null || key.GetValue("SystemComponent") is 1)
                    {
                        continue;
                    }

                    var display = key.GetValue("DisplayName") as string;
                    var publisher = key.GetValue("Publisher") as string ?? string.Empty;
                    var uninstallString = key.GetValue("UninstallString") as string ?? string.Empty;
                    var folder = ExistingDirectory(key.GetValue("InstallLocation") as string)
                                 ?? TryDirectoryOf(key.GetValue("DisplayIcon") as string);

                    if (folder is null
                        || string.IsNullOrWhiteSpace(display)
                        || IsIgnoredFolder(display)
                        || IsIgnoredFolder(Path.GetFileName(folder)))
                    {
                        continue;
                    }

                    var launcher = keyName.StartsWith("AmazonGames/", StringComparison.OrdinalIgnoreCase)
                                   || uninstallString.Contains("Amazon Game Remover", StringComparison.OrdinalIgnoreCase)
                        ? "Amazon"
                        : LauncherPublishers
                            .Where(item => publisher.Contains(item.Publisher, StringComparison.OrdinalIgnoreCase))
                            .Select(item => item.Launcher)
                            .FirstOrDefault();

                    if (launcher is not null)
                    {
                        launcherGames.Add(new GameCandidate(launcher, folder, display));
                    }
                    else if (LooksLikeGame(folder))
                    {
                        otherGames.Add(new GameCandidate(OtherLauncher, folder, display));
                    }
                }
            }
            catch
            {
                // Registry access is best effort.
            }
        }
    }

    private static IEnumerable<GameCandidate> ReadUbisoftInstalls()
    {
        var results = new List<GameCandidate>();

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
                        results.Add(new GameCandidate("Ubisoft", folder, Path.GetFileName(folder.TrimEnd('\\', '/'))));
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

    private static IEnumerable<GameCandidate> ReadGogRegistryGames()
    {
        var results = new List<GameCandidate>();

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
                        results.Add(new GameCandidate("GOG", folder, display));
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

    /// Launchers such as Rockstar and the old Origin client write one key per game
    /// with its install folder.
    private static IEnumerable<GameCandidate> ReadRegistryInstallDirs(string keyPath, string valueName, string launcher)
    {
        var results = new List<GameCandidate>();

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var parent = baseKey.OpenSubKey(keyPath);
            if (parent is null)
            {
                return results;
            }

            foreach (var name in parent.GetSubKeyNames())
            {
                using var game = parent.OpenSubKey(name);
                var folder = ExistingDirectory(game?.GetValue(valueName) as string);
                if (folder is not null && !IsIgnoredFolder(name) && !IsIgnoredFolder(Path.GetFileName(folder)))
                {
                    results.Add(new GameCandidate(launcher, folder, name));
                }
            }
        }
        catch
        {
            // Registry access is best effort.
        }

        return results;
    }

    /// Meta (Oculus) libraries the user added; games live in each library's Software folder.
    private static IEnumerable<string> ReadOculusLibraries()
    {
        var results = new List<string>();

        try
        {
            using var libraries = Registry.CurrentUser.OpenSubKey(@"Software\Oculus VR, LLC\Oculus\Libraries");
            if (libraries is null)
            {
                return results;
            }

            foreach (var name in libraries.GetSubKeyNames())
            {
                using var library = libraries.OpenSubKey(name);
                if (library?.GetValue("OriginalPath") is string path && !string.IsNullOrWhiteSpace(path))
                {
                    results.Add(Path.Combine(path, "Software"));
                }
            }
        }
        catch
        {
            // Registry access is best effort.
        }

        return results;
    }

    private static string? StringProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString()))
            {
                return value.GetString();
            }
        }

        return null;
    }

    private static IReadOnlyList<GameCandidate> Distinct(IEnumerable<GameCandidate> candidates) =>
        candidates
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.Folder))
            .GroupBy(candidate => SafeNormalize(candidate.Folder), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();

    private static string SafeNormalize(string path)
    {
        try
        {
            return PathSafety.Normalize(path);
        }
        catch
        {
            return path;
        }
    }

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
