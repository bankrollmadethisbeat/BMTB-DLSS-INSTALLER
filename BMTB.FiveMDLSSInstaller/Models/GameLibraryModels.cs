using System.Text.Json.Serialization;

namespace BMTB.FiveMDLSSInstaller.Models;

public sealed record DetectedLauncher(string Name, bool Found, string? Path);

public sealed record DiscoveredGame(string DisplayName, string LauncherName, string InstallFolder, FiveMLocation Location)
{
    public const string ManualLauncher = "Manual";

    public bool IsManual => LauncherName.Equals(ManualLauncher, StringComparison.OrdinalIgnoreCase);

    /// Wide banner art the launcher already keeps on disk (Steam's library cache, an Xbox
    /// package splash). Null when there is none; the library then draws one from the icon.
    public string? ArtworkPath { get; init; }
}

public sealed record GameLibraryScan(IReadOnlyList<DetectedLauncher> Launchers, IReadOnlyList<DiscoveredGame> Games)
{
    public IReadOnlyList<DetectedLauncher> FoundLaunchers => Launchers.Where(launcher => launcher.Found).ToArray();

    public string LauncherSummary => FoundLaunchers.Count != 0
        ? string.Join(" · ", FoundLaunchers.Select(launcher => launcher.Name))
        : "No game launchers found";
}

/// One folder that might hold a game. When <see cref="SearchOneLevelDown"/> is set and
/// the folder itself has no game executable, each of its sub-folders is tried instead
/// (a "Games\Some Game\Some Game\game.exe" layout).
public sealed record GameCandidate(
    string Launcher,
    string Folder,
    string? DisplayName,
    bool SearchOneLevelDown = false,
    string? SteamAppId = null);

/// Where each launcher keeps its games. Tests pass fake roots; the app reads the machine.
public sealed class GameLibraryRoots
{
    public string? SteamRoot { get; init; }

    public string? EpicManifestsDirectory { get; init; }

    public string? FiveMAppPath { get; init; }

    public string? GogGamesDirectory { get; init; }

    /// Xbox app install folders on every drive, as listed in each drive's .GamingRoot.
    public IReadOnlyList<string> XboxGamesDirectories { get; init; } = Array.Empty<string>();

    public string? RockstarGamesDirectory { get; init; }

    public string? EaGamesDirectory { get; init; }

    /// Launcher installs read from the registry and from launcher data files.
    public IReadOnlyList<GameCandidate> ExtraFolders { get; init; } = Array.Empty<GameCandidate>();

    /// Folders where every sub-folder is one game, such as D:\Games or itch.io's apps folder.
    public IReadOnlyList<(string Launcher, string Folder)> GameParentFolders { get; init; } =
        Array.Empty<(string, string)>();

    /// Folders such as Program Files whose sub-folders are listed only when they look like a game.
    public IReadOnlyList<string> SearchFolders { get; init; } = Array.Empty<string>();

    /// Games with no launcher: ones Windows itself recorded, and installed programs that look
    /// like games. Scanned last, so a launcher's own entry for the same folder wins.
    public IReadOnlyList<GameCandidate> OtherFolders { get; init; } = Array.Empty<GameCandidate>();

    /// Launchers whose app is installed, whether or not any of their games are.
    public IReadOnlyCollection<string> InstalledLaunchers { get; init; } = Array.Empty<string>();
}

public sealed class AppSettings
{
    [JsonPropertyName("manualGames")]
    public List<ManualGameEntry> ManualGames { get; set; } = new();
}

public sealed class ManualGameEntry
{
    [JsonPropertyName("folder")]
    public string Folder { get; set; } = string.Empty;

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; set; }
}
