using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

/// The game picker (Release: FiveM installs only) and the test build's game library:
/// launcher scanning, search, manually added folders, and icons.
public sealed partial class GameLibraryViewModel : ObservableObject
{
    private readonly IShell _shell;
    private readonly LoggingService _log;
    private readonly FiveMDetectionService _fiveM;
    private readonly InstallStatusService _status;
    private readonly GameLibraryService _library;
    private readonly ManualGameStore _manualGames;

    private readonly Dictionary<string, ImageSource?> _launcherIcons = new(StringComparer.OrdinalIgnoreCase);

    public GameLibraryViewModel(
        IShell shell,
        LoggingService log,
        FiveMDetectionService fiveM,
        InstallStatusService status,
        GameLibraryService library,
        ManualGameStore manualGames)
    {
        _shell = shell;
        _log = log;
        _fiveM = fiveM;
        _status = status;
        _library = library;
        _manualGames = manualGames;
    }

    private const int BannerDecodeWidth = 560;

    private static bool IsDebugBuild => AppConstants.IsDebugBuild;

    public ObservableCollection<GameOption> GameOptions { get; } = new();

    public ObservableCollection<GameOption> VisibleGameOptions { get; } = new();

    public ObservableCollection<LauncherFilter> LauncherFilters { get; } = new();

    private string? _launcherFilter;

    [ObservableProperty]
    private GameOption? _selectedGame;

    [ObservableProperty]
    private string _gameScanStatus = "Reading game launchers...";

    [ObservableProperty]
    private string _launcherSummary = string.Empty;

    [ObservableProperty]
    private string _gameSearchText = string.Empty;

    [ObservableProperty]
    private bool _isScanningGames;

    [ObservableProperty]
    private bool _hasVisibleGames;

    [ObservableProperty]
    private string _emptyGamesMessage = "No games found yet.";

    public string GamePickerTitle => IsDebugBuild ? "CHOOSE A GAME" : "CHOOSE FIVEM";

    public string AddGameToolTip => IsDebugBuild
        ? "Pick a folder. The installer reads the game executable from that folder or a common subfolder such as bin\\x64."
        : "Pick your FiveM.app folder.";

    public async Task ScanGamesAsync()
    {
        if (IsScanningGames)
        {
            return;
        }

        IsScanningGames = true;
        GameSearchText = string.Empty;
        GameOptions.Clear();
        RefreshVisibleGames();
        GameScanStatus = "Reading game launchers...";
        LauncherSummary = string.Empty;
        EmptyGamesMessage = "Reading game launchers...";

        var progress = new Progress<string>(status =>
        {
            GameScanStatus = status;
            EmptyGamesMessage = status;
        });

        try
        {
            var scan = await _library.ScanMachineAsync(progress, fiveMOnly: !IsDebugBuild).ConfigureAwait(true);
            GameOptions.Clear();
            foreach (var game in scan.Games)
            {
                if (!IsDebugBuild && game.Location.Kind != GameKind.FiveM)
                {
                    continue;
                }

                var option = new GameOption(game)
                {
                    IsSelected = IsCurrent(game.Location)
                };
                GameOptions.Add(option);
            }

            LauncherSummary = scan.LauncherSummary;
            EmptyGamesMessage = IsDebugBuild
                ? "No matching games. Add a game folder or try another search."
                : "No matching FiveM install. Add your FiveM.app folder or try another search.";
            MergeManualGames();
            RebuildLauncherFilters();
            ApplyLibraryVisuals(scan.FoundLaunchers);
            RefreshVisibleGames();
            GameScanStatus = GameOptions.Count == 0
                ? (IsDebugBuild
                    ? "No game files were found. Add a folder that contains the game executable."
                    : "FiveM was not found. Add your FiveM.app folder.")
                : IsDebugBuild
                    ? LibrarySummary()
                    : $"Found {GameOptions.Count} game{(GameOptions.Count == 1 ? "" : "s")}.";
            SelectedGame = GameOptions.FirstOrDefault(option => option.IsSelected);
        }
        catch (Exception ex)
        {
            _log.Error("Game launcher scan failed.", ex);
            GameScanStatus = IsDebugBuild
                ? "Launchers could not be read. You can still add a game folder."
                : "FiveM could not be read automatically. You can still add your FiveM.app folder.";
            EmptyGamesMessage = GameScanStatus;
            MergeManualGames();
            RebuildLauncherFilters();
            ApplyLibraryVisuals(Array.Empty<DetectedLauncher>());
            RefreshVisibleGames();
        }
        finally
        {
            IsScanningGames = false;
        }
    }

    /// Refreshes the "DLSS installed" badge on each game after an install or restore.
    public void UpdateInstallMarks()
    {
        if (!IsDebugBuild)
        {
            return;
        }

        foreach (var option in GameOptions)
        {
            option.HasDlssInstalled = _status.HasBmtbInstall(option.Game.Location);
        }
    }

    [RelayCommand]
    private Task RefreshGamesAsync() => ScanGamesAsync();

    [RelayCommand]
    private void AddGame()
    {
        if (IsScanningGames)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Select the folder that contains the game executable",
            Multiselect = false
        };

        if (_shell.Location.IsValid)
        {
            dialog.InitialDirectory = _shell.Location.AppPath;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var candidate = _fiveM.Validate(
            dialog.FolderName,
            FiveMLocationSource.UserSelected,
            launcherName: DiscoveredGame.ManualLauncher);

        if (!candidate.IsValid)
        {
            _shell.ShowToast(candidate.ValidationMessage ?? (IsDebugBuild
                ? "No game executable was found in that folder."
                : "Select your FiveM.app folder."));
            return;
        }

        if (!IsDebugBuild && candidate.Kind != GameKind.FiveM)
        {
            _shell.ShowToast("Select your FiveM.app folder.");
            return;
        }

        if (GameOptions.Any(option => PathSafety.SamePath(option.Game.Location.AppPath, candidate.AppPath)))
        {
            _shell.ShowToast($"{candidate.DisplayName} is already in the list.");
            return;
        }

        _manualGames.Add(dialog.FolderName, candidate.DisplayName);

        var option = new GameOption(ManualGameStore.FromLocation(candidate, dialog.FolderName));
        ApplyGameVisuals(option);
        GameOptions.Insert(0, option);
        GameSearchText = string.Empty;
        _launcherFilter = null;
        RebuildLauncherFilters();
        RefreshVisibleGames();
        Select(option);

        _ = _shell.SelectLocationAsync(candidate, announce: false);

        var exe = candidate.GameExecutableName;
        _shell.ShowToast(string.IsNullOrWhiteSpace(exe)
            ? $"Added {candidate.DisplayName}."
            : $"Added {candidate.DisplayName} ({exe}).");
    }

    [RelayCommand]
    private void RemoveManualGame(GameOption? option)
    {
        if (option is null || !option.IsManual)
        {
            return;
        }

        _manualGames.Remove(option.Game.InstallFolder);
        GameOptions.Remove(option);
        if (SelectedGame == option)
        {
            SelectedGame = GameOptions.FirstOrDefault();
            if (SelectedGame is not null)
            {
                SelectedGame.IsSelected = true;
                _ = _shell.SelectLocationAsync(SelectedGame.Game.Location, announce: false);
            }
        }
        RebuildLauncherFilters();
        RefreshVisibleGames();
        _shell.ShowToast($"{option.Title} was removed from the list.");
    }

    [RelayCommand]
    private async Task SelectGameAsync(GameOption? option)
    {
        if (option is null)
        {
            return;
        }

        Select(option);

        var announce = _shell.Overlay == OverlayKind.GamePicker;
        _shell.Overlay = OverlayKind.None;
        await _shell.SelectLocationAsync(option.Game.Location, announce).ConfigureAwait(true);
    }

    private void Select(GameOption option)
    {
        foreach (var game in GameOptions)
        {
            game.IsSelected = game == option;
        }

        SelectedGame = option;
    }

    private bool IsCurrent(FiveMLocation location) =>
        _shell.Location.IsValid && PathSafety.SamePath(_shell.Location.AppPath, location.AppPath);

    partial void OnGameSearchTextChanged(string value) => RefreshVisibleGames();

    [RelayCommand]
    private void SelectLauncherFilter(LauncherFilter? filter)
    {
        _launcherFilter = filter?.Launcher;
        foreach (var item in LauncherFilters)
        {
            item.IsSelected = item == filter;
        }

        RefreshVisibleGames();
    }

    private void RefreshVisibleGames()
    {
        VisibleGameOptions.Clear();
        var query = GameSearchText.Trim();

        foreach (var option in GameOptions)
        {
            if (_launcherFilter is not null
                && !string.Equals(option.LauncherName, _launcherFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (query.Length == 0
                || option.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || option.LauncherName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || option.ExeDisplay.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                VisibleGameOptions.Add(option);
            }
        }

        HasVisibleGames = VisibleGameOptions.Count > 0;
    }

    private void RebuildLauncherFilters()
    {
        LauncherFilters.Clear();
        if (!IsDebugBuild || GameOptions.Count == 0)
        {
            _launcherFilter = null;
            return;
        }

        LauncherFilters.Add(new LauncherFilter(null, GameOptions.Count));
        foreach (var group in GameOptions
                     .GroupBy(option => option.LauncherName, StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(group => group.Count())
                     .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            LauncherFilters.Add(new LauncherFilter(group.Key, group.Count())
            {
                Icon = _launcherIcons.GetValueOrDefault(group.Key)
            });
        }

        var active = LauncherFilters.FirstOrDefault(filter =>
            string.Equals(filter.Launcher, _launcherFilter, StringComparison.OrdinalIgnoreCase)) ?? LauncherFilters[0];
        _launcherFilter = active.Launcher;
        active.IsSelected = true;

        if (!IsScanningGames)
        {
            GameScanStatus = LibrarySummary();
        }
    }

    private string LibrarySummary()
    {
        var games = GameOptions.Count;
        var launchers = GameOptions
            .Select(option => option.LauncherName)
            .Where(name => !string.Equals(name, GameLibraryService.OtherLauncher, StringComparison.OrdinalIgnoreCase)
                           && !string.Equals(name, DiscoveredGame.ManualLauncher, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var text = $"{games} game{(games == 1 ? "" : "s")}";
        return launchers == 0 ? text : $"{text} across {launchers} launcher{(launchers == 1 ? "" : "s")}";
    }

    private void MergeManualGames()
    {
        foreach (var game in _manualGames.LoadValidGames(_fiveM))
        {
            if (!IsDebugBuild && game.Location.Kind != GameKind.FiveM)
            {
                continue;
            }

            if (GameOptions.Any(existing => PathSafety.SamePath(existing.Game.Location.AppPath, game.Location.AppPath)))
            {
                continue;
            }

            GameOptions.Add(new GameOption(game)
            {
                IsSelected = IsCurrent(game.Location)
            });
        }
    }

    private void ApplyLibraryVisuals(IReadOnlyList<DetectedLauncher> launchers)
    {
        if (!IsDebugBuild)
        {
            return;
        }

        UpdateInstallMarks();

        var snapshot = GameOptions.ToArray();
        var foundLaunchers = launchers.Where(item => item.Found).ToArray();

        _ = Task.Run(() =>
        {
            var map = new Dictionary<string, ImageSource?>(StringComparer.OrdinalIgnoreCase);
            foreach (var launcher in foundLaunchers)
            {
                var exe = GameLibraryService.ResolveLauncherExecutable(launcher.Name, launcher.Path);
                map[launcher.Name] = NativeIconService.Extract(exe);
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
            {
                return;
            }

            foreach (var option in snapshot)
            {
                map.TryGetValue(option.LauncherName, out var launcherIcon);
                if (launcherIcon is null)
                {
                    var exe = GameLibraryService.ResolveLauncherExecutable(option.LauncherName);
                    launcherIcon = NativeIconService.Extract(exe);
                    if (launcherIcon is not null)
                    {
                        map[option.LauncherName] = launcherIcon;
                    }
                }

                var icon = NativeIconService.Extract(option.Game.Location.LauncherPath);
                var banner = NativeIconService.LoadImage(option.Game.ArtworkPath, BannerDecodeWidth);
                dispatcher.InvokeAsync(() =>
                {
                    option.LauncherIcon = launcherIcon;
                    option.Icon = icon;
                    option.Banner = banner;
                });
            }

            dispatcher.InvokeAsync(() =>
            {
                foreach (var pair in map)
                {
                    _launcherIcons[pair.Key] = pair.Value;
                }

                foreach (var filter in LauncherFilters)
                {
                    if (filter.Launcher is not null && map.TryGetValue(filter.Launcher, out var icon))
                    {
                        filter.Icon = icon;
                    }
                }
            });
        });
    }

    private void ApplyGameVisuals(GameOption option)
    {
        if (!IsDebugBuild)
        {
            return;
        }

        option.HasDlssInstalled = _status.HasBmtbInstall(option.Game.Location);
        option.Icon = NativeIconService.Extract(option.Game.Location.LauncherPath);
        option.Banner = NativeIconService.LoadImage(
            option.Game.ArtworkPath ?? GameArtworkService.FindXboxPackageImage(
                option.Game.Location.LauncherPath, "SplashScreenImage"),
            BannerDecodeWidth);

        if (_launcherIcons.TryGetValue(option.LauncherName, out var launcherIcon))
        {
            option.LauncherIcon = launcherIcon;
        }
        else
        {
            var exe = GameLibraryService.ResolveLauncherExecutable(option.LauncherName);
            option.LauncherIcon = NativeIconService.Extract(exe);
            if (option.LauncherIcon is not null)
            {
                _launcherIcons[option.LauncherName] = option.LauncherIcon;
            }
        }
    }
}
