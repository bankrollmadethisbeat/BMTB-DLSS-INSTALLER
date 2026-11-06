using System.Text.Json.Serialization;

namespace BMTB.FiveMDLSSInstaller.Models;

public sealed record DetectedLauncher(string Name, bool Found, string? Path);

public sealed record DiscoveredGame(string DisplayName, string LauncherName, string InstallFolder, FiveMLocation Location)
{
    public const string ManualLauncher = "Manual";

    public bool IsManual => LauncherName.Equals(ManualLauncher, StringComparison.OrdinalIgnoreCase);
}

public sealed record GameLibraryScan(IReadOnlyList<DetectedLauncher> Launchers, IReadOnlyList<DiscoveredGame> Games)
{
    public IReadOnlyList<DetectedLauncher> FoundLaunchers => Launchers.Where(launcher => launcher.Found).ToArray();

    public string LauncherSummary => FoundLaunchers.Count != 0
        ? string.Join(" · ", FoundLaunchers.Select(launcher => launcher.Name))
        : "No game launchers found";
}

/// Where each launcher keeps its games. Tests pass fake roots; the app reads the machine.
public sealed class GameLibraryRoots
{
    public string? SteamRoot { get; init; }

    public string? EpicManifestsDirectory { get; init; }

    public string? FiveMAppPath { get; init; }

    public string? GogGamesDirectory { get; init; }

    public string? XboxGamesDirectory { get; init; }

    public string? RockstarGamesDirectory { get; init; }

    public string? EaGamesDirectory { get; init; }

    public IReadOnlyList<(string Launcher, string Folder, string? DisplayName)> ExtraFolders { get; init; } =
        Array.Empty<(string, string, string?)>();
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
