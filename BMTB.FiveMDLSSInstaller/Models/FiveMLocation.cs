namespace BMTB.FiveMDLSSInstaller.Models;

public enum FiveMLocationSource
{
    None,
    DefaultLocalAppData,
    UserSelected,
    DeveloperFixture,
    LauncherScan
}

public enum GameKind
{
    Unknown,
    FiveM,
    Generic
}

public sealed record FiveMLocation
{
    public required string AppPath { get; init; }
    public required bool IsValid { get; init; }
    public required FiveMLocationSource Source { get; init; }
    public string? ValidationMessage { get; init; }
    public string? LauncherPath { get; init; }
    public GameKind Kind { get; init; } = GameKind.Unknown;
    public string DisplayName { get; init; } = "FiveM";
    public string? GameExecutableName { get; init; }
    public string? LauncherName { get; init; }
    public IReadOnlyList<string> LockProcessNames { get; init; } = Array.Empty<string>();

    public bool IsGenericGame => Kind == GameKind.Generic;

    public bool UsesPluginsSubfolder => Kind != GameKind.Generic;

    /// FiveM loads from FiveM.app\plugins. Other games get ReShade next to the exe.
    public string PluginsPath => UsesPluginsSubfolder
        ? Path.Combine(AppPath, "plugins")
        : AppPath;

    public string BackupRootPath => Path.Combine(AppPath, AppConstants.BackupFolderName);

    public string ProductLabel => Kind == GameKind.Generic
        ? (string.IsNullOrWhiteSpace(DisplayName) ? "this game" : DisplayName)
        : "FiveM";

    public string FoundCheckLabel => Kind == GameKind.Generic ? "Game" : "FiveM";

    public string ClosedCheckLabel => Kind == GameKind.Generic ? "Game Closed" : "FiveM Closed";

    public static FiveMLocation Invalid(string path, string message, FiveMLocationSource source) => new()
    {
        AppPath = path,
        IsValid = false,
        Source = source,
        Kind = GameKind.Unknown,
        DisplayName = "FiveM",
        ValidationMessage = message
    };

    public static readonly FiveMLocation NotFound = new()
    {
        AppPath = string.Empty,
        IsValid = false,
        Source = FiveMLocationSource.None,
        Kind = GameKind.Unknown,
        DisplayName = "FiveM",
        ValidationMessage = "No game folder was found automatically. Select FiveM.app or a game folder."
    };
}
