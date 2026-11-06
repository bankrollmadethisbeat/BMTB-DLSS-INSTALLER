using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

public enum MainContent
{
    Dashboard,
    Installing,
    Completed
}

public enum OverlayKind
{
    None,
    PackagePicker,
    GamePicker,
    RestoreConfirm,
    GpuMismatch,
    About,
    Advanced,
    Update,
    UpdateDownload,
    Error
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly LoggingService _log;
    private readonly FiveMDetectionService _fiveM;
    private readonly GpuDetectionService _gpu;
    private readonly ProcessDetectionService _processes;
    private readonly PayloadService _payload;
    private readonly BackupService _backup;
    private readonly InstallerService _installer;
    private readonly RestoreService _restore;
    private readonly InstallStatusService _status;
    private readonly HealthCheckService _health;
    private readonly DiagnosticsService _diagnostics;
    private readonly GitHubUpdateService _updates;
    private readonly UpdateStateStore _updateState;
    private readonly UpdateApplyService _updateApply;
    private readonly GameLibraryService _library;
    private readonly ManualGameStore _manualGames;

    private CancellationTokenSource? _operationCts;
    private FolderChangeWatcher? _pluginsWatcher;
    private InstallStatusKind? _lastStatusKind;
    private GitHubReleaseInfo? _pendingRelease;
    private string? _verifiedUpdatePath;
    private DlssPackageType _pendingPackage;
    private InstallOperation _pendingOperation = InstallOperation.Install;

    private readonly Dictionary<string, System.Windows.Media.ImageSource?> _launcherIcons = new(StringComparer.OrdinalIgnoreCase);

    public MainViewModel(
        LoggingService log,
        FiveMDetectionService fiveM,
        GpuDetectionService gpu,
        ProcessDetectionService processes,
        PayloadService payload,
        BackupService backup,
        InstallerService installer,
        RestoreService restore,
        InstallStatusService status,
        HealthCheckService health,
        DiagnosticsService diagnostics,
        GitHubUpdateService updates,
        UpdateStateStore updateState,
        UpdateApplyService updateApply,
        GameLibraryService library,
        ManualGameStore manualGames)
    {
        _log = log;
        _fiveM = fiveM;
        _gpu = gpu;
        _processes = processes;
        _payload = payload;
        _backup = backup;
        _installer = installer;
        _restore = restore;
        _status = status;
        _health = health;
        _diagnostics = diagnostics;
        _updates = updates;
        _updateState = updateState;
        _updateApply = updateApply;
        _library = library;
        _manualGames = manualGames;

        PackageOptions = new ObservableCollection<PackageOption>
        {
            new(DlssPackageType.Rtx20_30_40, "RTX 2060 · 3060 · 3080 · 4060 · 4070 · 4090 and similar"),
            new(DlssPackageType.Rtx50, "RTX 5060 · 5070 · 5070 Ti · 5080 · 5090")
        };

        UseStageRows(InstallStageInfo.Ordered.Select(stage => stage.Label()));
    }

    // ---------------------------------------------------------------- state

    [ObservableProperty]
    private MainContent _content = MainContent.Dashboard;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DismissOverlayCommand))]
    private OverlayKind _overlay = OverlayKind.None;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private int _currentStep = 1;

    public ObservableCollection<HealthCheckItem> HealthItems { get; } = new();

    public ObservableCollection<StageRow> StageRows { get; } = new();

    public ObservableCollection<PackageOption> PackageOptions { get; }

    public ObservableCollection<GameOption> GameOptions { get; } = new();

    public ObservableCollection<GameOption> VisibleGameOptions { get; } = new();

    [ObservableProperty]
    private GameOption? _selectedGame;

    // ---------------------------------------------------------------- FiveM

    [ObservableProperty]
    private FiveMLocation _location = FiveMLocation.NotFound;

    [ObservableProperty]
    private string _fiveMStatusText = "Checking...";

    [ObservableProperty]
    private StatusLevel _fiveMStatusLevel = StatusLevel.Working;

    [ObservableProperty]
    private string _fiveMPathDisplay = string.Empty;

    [ObservableProperty]
    private string _fiveMPathFull = string.Empty;

    [ObservableProperty]
    private string _gameCardLabel = "FIVEM INSTALLATION";

    [ObservableProperty]
    private string _gameFolderHint = "FiveM.app";

    [ObservableProperty]
    private string _dashboardHeadline = "DLSS 5";

    [ObservableProperty]
    private string _dashboardSubtitle = "Install the correct DLSS package in just a few clicks.";

    [ObservableProperty]
    private string _restoreActionText = "Restore Original FiveM Files";

    [ObservableProperty]
    private string _restoreConfirmTitle = "Restore Original FiveM Files?";

    [ObservableProperty]
    private string _restoreConfirmBody = "Unrelated FiveM files will not be changed.";

    [ObservableProperty]
    private string _launchActionText = "LAUNCH FIVEM";

    [ObservableProperty]
    private bool _showGenericGameWarning;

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

    // ------------------------------------------------------------------ GPU

    [ObservableProperty]
    private GpuInfo? _gpuInfo;

    [ObservableProperty]
    private string _gpuStatusText = "Checking...";

    [ObservableProperty]
    private StatusLevel _gpuStatusLevel = StatusLevel.Working;

    [ObservableProperty]
    private string _gpuName = "Detecting graphics card...";

    [ObservableProperty]
    private DlssPackageType _selectedPackage = DlssPackageType.Rtx20_30_40;

    [ObservableProperty]
    private bool _packageChosenManually;

    [ObservableProperty]
    private string _packageNote = "Automatically selected from your detected GPU.";

    [ObservableProperty]
    private string _gpuMismatchMessage = string.Empty;

    // --------------------------------------------------------------- status

    [ObservableProperty]
    private InstallStatus _installStatus = InstallStatus.NotInstalled;

    [ObservableProperty]
    private string _installStatusHeadline = "Checking...";

    [ObservableProperty]
    private StatusLevel _installStatusLevel = StatusLevel.Working;

    [ObservableProperty]
    private string _readyMessage = "Checking your system...";

    [ObservableProperty]
    private bool _existingModsDetected;

    [ObservableProperty]
    private bool _backupAvailable;

    [ObservableProperty]
    private StatusLevel _backupStatusLevel = StatusLevel.Neutral;

    [ObservableProperty]
    private string _primaryActionText = "INSTALL DLSS 5";

    [ObservableProperty]
    private bool _primaryActionEnabled;

    [ObservableProperty]
    private bool _canRepair;

    [ObservableProperty]
    private bool _canRestore;

    // ------------------------------------------------------------- progress

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _progressMessage = "Preparing installation...";

    [ObservableProperty]
    private string _progressTitle = "Installing DLSS 5";

    // -------------------------------------------------------------- results

    [ObservableProperty]
    private string _resultTitle = string.Empty;

    [ObservableProperty]
    private string _resultSubtitle = string.Empty;

    [ObservableProperty]
    private string _errorTitle = "INSTALLATION FAILED";

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _errorDetails = string.Empty;

    [ObservableProperty]
    private bool _showErrorDetails;

    // --------------------------------------------------------------- extras

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    [ObservableProperty]
    private bool _toastVisible;

    [ObservableProperty]
    private string _diagnosticsReport = string.Empty;

    [ObservableProperty]
    private string _logText = string.Empty;

    // -------------------------------------------------------------- updates

    [ObservableProperty]
    private bool _updateAvailable;

    [ObservableProperty]
    private string _updateVersionText = string.Empty;

    [ObservableProperty]
    private string _updateNotes = string.Empty;

    [ObservableProperty]
    private string _updateSummary = string.Empty;

    [ObservableProperty]
    private string _updateCheckStatus = "Not checked yet";

    [ObservableProperty]
    private double _downloadPercent;

    [ObservableProperty]
    private string _downloadDetail = string.Empty;

    [ObservableProperty]
    private string _downloadStage = "Downloading update";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DismissOverlayCommand))]
    private bool _updateReadyToRestart;

    // ------------------------------------------------------------ constants

    public string AppTitle => IsDebugBuild
        ? AppConstants.AppName + " (Test)"
        : AppConstants.AppName;

    public string VersionLabel => AppConstants.DisplayVersion;

    public string VersionWithBuild => AppConstants.VersionWithBuild;

    public string Disclaimer => AppConstants.Disclaimer;

    public string UpdateChannel => UpdateConfig.UpdateChannel;

    public string LogFilePath => _log.LogFilePath;

    public bool IsDebugBuild =>
#if DEBUG
        true;
#else
        false;
#endif

    public string BrowseButtonText => IsDebugBuild ? "Choose Game" : "Choose FiveM";

    public string GamePickerTitle => IsDebugBuild ? "CHOOSE A GAME" : "CHOOSE FIVEM";

    public string AddGameToolTip => IsDebugBuild
        ? "Pick a folder. The installer reads the game executable from that folder or a common subfolder such as bin\\x64."
        : "Pick your FiveM.app folder.";

    // ------------------------------------------------------------- start-up

    public async Task InitializeAsync()
    {
        _log.Info($"{AppConstants.AppName} {AppConstants.VersionWithBuild} started.");

        await DetectEverythingAsync().ConfigureAwait(true);

        if (IsDebugBuild)
        {
            await ScanGamesAsync().ConfigureAwait(true);
        }

        // HTTP is already async. Do not hop to a worker thread: the result
        // must update the dashboard banner on the UI thread. The window is
        // already visible, so GitHub latency never blocks first paint.
        await CheckForUpdatesAsync(userRequested: false).ConfigureAwait(true);
    }

    private async Task DetectEverythingAsync()
    {
#if DEBUG
        // Debug builds always have a safe fixture to work against.
        DevFixture.EnsureCreated(_log);
#endif

        var detected = _fiveM.DetectDefault();
        ApplyLocation(detected, announce: false);

        await RecoverInterruptedOperationAsync().ConfigureAwait(true);

        var gpu = await _gpu.DetectAsync().ConfigureAwait(true);
        ApplyGpu(gpu);

        await RefreshStatusAsync(announceExternalChanges: true).ConfigureAwait(true);
    }

    private async Task RecoverInterruptedOperationAsync()
    {
        if (!Location.IsValid || _processes.IsGameRunning(Location, out _))
        {
            return;
        }

        try
        {
            if (await _backup.RecoverInterruptedSessionAsync(Location).ConfigureAwait(true))
            {
                ShowToast("A previous operation was interrupted. Your files were put back to how they were before it.");
            }
        }
        catch (Exception ex)
        {
            _log.Error("Interrupted operation could not be rolled back at startup.", ex);
        }
    }

    private void ApplyLocation(FiveMLocation location, bool announce)
    {
        Location = location;
        _lastStatusKind = null;
        WatchPluginsFolder(location);
        FiveMPathFull = location.AppPath;
        FiveMPathDisplay = PathSafety.Shorten(location.AppPath);
        GameCardLabel = location.IsGenericGame ? "GAME FOLDER" : "FIVEM INSTALLATION";
        GameFolderHint = !string.IsNullOrWhiteSpace(location.LauncherName)
            ? location.LauncherName
            : location.IsGenericGame
                ? (location.GameExecutableName ?? "Game folder")
                : "FiveM.app";
        DashboardHeadline = location.IsGenericGame ? $"{location.ProductLabel} DLSS 5" : "FiveM DLSS 5";
        DashboardSubtitle = location.IsGenericGame
            ? "Experimental test — files install next to the game executable."
            : "Install the correct DLSS package in just a few clicks.";
        RestoreActionText = location.IsGenericGame
            ? "Restore Original Game Files"
            : "Restore Original FiveM Files";
        RestoreConfirmTitle = location.IsGenericGame
            ? "Restore Original Game Files?"
            : "Restore Original FiveM Files?";
        RestoreConfirmBody = location.IsGenericGame
            ? "Unrelated game files will not be changed."
            : "Unrelated FiveM files will not be changed.";
        LaunchActionText = location.IsGenericGame
            ? $"LAUNCH {location.ProductLabel.ToUpperInvariant()}"
            : "LAUNCH FIVEM";
        ShowGenericGameWarning = location.IsValid && location.IsGenericGame;

        if (location.IsValid)
        {
            FiveMStatusText = "Detected";
            FiveMStatusLevel = StatusLevel.Success;
        }
        else
        {
            FiveMStatusText = string.IsNullOrWhiteSpace(location.AppPath) ? "Not found" : "Invalid folder";
            FiveMStatusLevel = StatusLevel.Error;
        }

        if (announce && location.IsValid)
        {
            ShowToast(location.IsGenericGame ? "Game folder updated." : "FiveM location updated.");
        }
    }

    private void ApplyGpu(GpuInfo gpu)
    {
        GpuInfo = gpu;
        GpuName = gpu.Name;

        switch (gpu.Support)
        {
            case GpuSupport.SupportedRtx:
                GpuStatusText = "Detected";
                GpuStatusLevel = StatusLevel.Success;
                break;
            case GpuSupport.UnsupportedGpu:
                GpuStatusText = "Unsupported or unknown GPU";
                GpuStatusLevel = StatusLevel.Warning;
                break;
            default:
                GpuStatusText = "Detection failed";
                GpuStatusLevel = StatusLevel.Warning;
                break;
        }

        if (!PackageChosenManually)
        {
            if (gpu.RecommendedPackage is { } recommended)
            {
                SelectedPackage = recommended;
                PackageNote = "Automatically selected from your detected GPU.";
            }
            else
            {
                PackageNote = "Automatic detection failed. Choose the package that matches your GPU.";
            }
        }

        SyncPackageOptions();
    }

    private void SyncPackageOptions()
    {
        foreach (var option in PackageOptions)
        {
            option.IsSelected = option.Package == SelectedPackage;
            option.IsRecommended = GpuInfo?.RecommendedPackage == option.Package;
        }
    }

    // -------------------------------------------------------------- refresh

    public async Task RefreshStatusAsync(bool announceExternalChanges = false)
    {
        SyncPackageOptions();

        var report = await _health
            .EvaluateAsync(Location, GpuInfo, SelectedPackage, PackageChosenManually)
            .ConfigureAwait(true);

        HealthItems.Clear();
        foreach (var item in report.Items)
        {
            HealthItems.Add(item);
        }

        BackupAvailable = Location.IsValid && _backup.HasOriginalBackup(Location);
        BackupStatusLevel = BackupAvailable ? StatusLevel.Success : StatusLevel.Neutral;
        CanRestore = _restore.CanRestore(Location);

        if (Location.IsValid)
        {
            InstallStatus = await _status.GetStatusAsync(Location, SelectedPackage).ConfigureAwait(true);
            ExistingModsDetected = _status.HasForeignGraphicsMod(Location, SelectedPackage);
        }
        else
        {
            InstallStatus = InstallStatus.NotInstalled;
            ExistingModsDetected = false;
        }

        InstallStatusHeadline = InstallStatus.Headline;
        InstallStatusLevel = InstallStatus.Kind switch
        {
            InstallStatusKind.Healthy => StatusLevel.Success,
            InstallStatusKind.NotInstalled => StatusLevel.Neutral,
            _ => StatusLevel.Warning
        };

        var action = DashboardActionPlanner.Plan(report, InstallStatus, ExistingModsDetected, SelectedPackage);
        PrimaryActionText = action.PrimaryText;
        PrimaryActionEnabled = action.PrimaryEnabled;
        ReadyMessage = action.ReadyMessage;
        CanRepair = action.ShowSecondaryRepair;
        _pendingOperation = action.Operation;

        if (InstallStatus.Kind is InstallStatusKind.Modified or InstallStatusKind.MissingFiles)
        {
            var notice = ExternalChangeNotice();
            ReadyMessage = notice;

            if (announceExternalChanges && _lastStatusKind != InstallStatus.Kind)
            {
                ShowToast(notice);
            }
        }

        _lastStatusKind = InstallStatus.Kind;
        UpdateInstallMarks();
    }

    private string ExternalChangeNotice()
    {
        var count = InstallStatus.ProblemFiles.Count;
        var files = count == 1 ? "1 DLSS file" : $"{count} DLSS files";

        return _status.GameUpdatedSince(Location, InstallStatus.InstalledUtc) is { } updatedUtc
            ? $"{Location.ProductLabel} was updated on {updatedUtc.LocalDateTime:MMM d} and changed {files}. Click Repair to put them back."
            : $"{files} changed since installation. Click Repair to put them back.";
    }

    /// Keeps the dashboard honest while the app stays open: a FiveM update that
    /// rewrites plugins shows up as "needs repair" without pressing Refresh.
    private void WatchPluginsFolder(FiveMLocation location)
    {
        _pluginsWatcher?.Dispose();
        _pluginsWatcher = null;

        if (!location.IsValid || !Directory.Exists(location.PluginsPath))
        {
            return;
        }

        try
        {
            _pluginsWatcher = new FolderChangeWatcher(location.PluginsPath, TimeSpan.FromSeconds(2));
            _pluginsWatcher.Changed += (_, _) => Application.Current?.Dispatcher.InvokeAsync(async () =>
            {
                if (!IsBusy && Location == location)
                {
                    await RefreshStatusAsync(announceExternalChanges: true).ConfigureAwait(true);
                }
            });
        }
        catch (Exception ex)
        {
            _log.Warn($"Plugins folder changes will not be noticed automatically: {ex.Message}");
        }
    }

    // ------------------------------------------------------------- commands

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var gpu = await _gpu.DetectAsync().ConfigureAwait(true);
        ApplyGpu(gpu);
        await RefreshStatusAsync().ConfigureAwait(true);
        ShowToast("System checks refreshed.");
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        Overlay = OverlayKind.GamePicker;
        await ScanGamesAsync().ConfigureAwait(true);
    }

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

        if (Location.IsValid)
        {
            dialog.InitialDirectory = Location.AppPath;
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
            ShowToast(candidate.ValidationMessage ?? (IsDebugBuild
                ? "No game executable was found in that folder."
                : "Select your FiveM.app folder."));
            return;
        }

        if (!IsDebugBuild && candidate.Kind != GameKind.FiveM)
        {
            ShowToast("Select your FiveM.app folder.");
            return;
        }

        if (GameOptions.Any(option => PathSafety.SamePath(option.Game.Location.AppPath, candidate.AppPath)))
        {
            ShowToast($"{candidate.DisplayName} is already in the list.");
            return;
        }

        _manualGames.Add(dialog.FolderName, candidate.DisplayName);

        var option = new GameOption(ManualGameStore.FromLocation(candidate, dialog.FolderName));
        ApplyGameVisuals(option);
        GameOptions.Insert(0, option);
        GameSearchText = string.Empty;
        RefreshVisibleGames();

        foreach (var game in GameOptions)
        {
            game.IsSelected = game == option;
        }

        SelectedGame = option;
        ApplyLocation(candidate, announce: false);
        _ = RefreshStatusAsync();

        var exe = candidate.GameExecutableName;
        ShowToast(string.IsNullOrWhiteSpace(exe)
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
                ApplyLocation(SelectedGame.Game.Location, announce: false);
                _ = RefreshStatusAsync();
            }
        }
        RefreshVisibleGames();
        ShowToast($"{option.Title} was removed from the list.");
    }

    [RelayCommand]
    private async Task SelectGameAsync(GameOption? option)
    {
        if (option is null)
        {
            return;
        }

        foreach (var game in GameOptions)
        {
            game.IsSelected = game == option;
        }

        SelectedGame = option;
        ApplyLocation(option.Game.Location, announce: Overlay == OverlayKind.GamePicker);
        Overlay = OverlayKind.None;
        await RefreshStatusAsync().ConfigureAwait(true);
    }

    private async Task ScanGamesAsync()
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
                    IsSelected = Location.IsValid && PathSafety.SamePath(Location.AppPath, game.Location.AppPath)
                };
                GameOptions.Add(option);
            }

            LauncherSummary = scan.LauncherSummary;
            EmptyGamesMessage = IsDebugBuild
                ? "No matching games. Add a game folder or try another search."
                : "No matching FiveM install. Add your FiveM.app folder or try another search.";
            MergeManualGames();
            ApplyLibraryVisuals(scan.FoundLaunchers);
            RefreshVisibleGames();
            GameScanStatus = GameOptions.Count == 0
                ? (IsDebugBuild
                    ? "No game files were found. Add a folder that contains the game executable."
                    : "FiveM was not found. Add your FiveM.app folder.")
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
            ApplyLibraryVisuals(Array.Empty<DetectedLauncher>());
            RefreshVisibleGames();
        }
        finally
        {
            IsScanningGames = false;
        }
    }

    partial void OnGameSearchTextChanged(string value) => RefreshVisibleGames();

    private void RefreshVisibleGames()
    {
        VisibleGameOptions.Clear();
        var query = GameSearchText.Trim();

        foreach (var option in GameOptions)
        {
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
                IsSelected = Location.IsValid && PathSafety.SamePath(Location.AppPath, game.Location.AppPath)
            });
        }
    }

    private void ApplyLibraryVisuals(IReadOnlyList<DetectedLauncher> launchers)
    {
        if (!IsDebugBuild)
        {
            return;
        }

        foreach (var option in GameOptions)
        {
            option.HasDlssInstalled = _status.HasBmtbInstall(option.Game.Location);
        }

        var snapshot = GameOptions.ToArray();
        var foundLaunchers = launchers.Where(item => item.Found).ToArray();

        _ = Task.Run(() =>
        {
            var map = new Dictionary<string, System.Windows.Media.ImageSource?>(StringComparer.OrdinalIgnoreCase);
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
                dispatcher.InvokeAsync(() =>
                {
                    option.LauncherIcon = launcherIcon;
                    option.Icon = icon;
                });
            }

            dispatcher.InvokeAsync(() =>
            {
                foreach (var pair in map)
                {
                    _launcherIcons[pair.Key] = pair.Value;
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

    private void UpdateInstallMarks()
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
    private void ShowPackagePicker()
    {
        SyncPackageOptions();
        Overlay = OverlayKind.PackagePicker;
    }

    [RelayCommand]
    private async Task SelectPackageAsync(PackageOption? option)
    {
        if (option is null)
        {
            return;
        }

        SelectedPackage = option.Package;
        PackageChosenManually = true;
        PackageNote = GpuInfo?.RecommendedPackage == option.Package
            ? "Matches your detected GPU."
            : "Selected manually.";

        SyncPackageOptions();
        Overlay = OverlayKind.None;
        ShowToast($"{option.Package.DisplayName()} selected.");
        await RefreshStatusAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task PrimaryActionAsync()
    {
        // A manual package that contradicts the detected GPU must be confirmed.
        if (PackageChosenManually
            && GpuInfo?.RecommendedPackage is { } recommended
            && recommended != SelectedPackage)
        {
            _pendingPackage = SelectedPackage;
            GpuMismatchMessage =
                $"{recommended.DisplayName()} was detected, but {SelectedPackage.DisplayName()} " +
                "was selected manually.";
            Overlay = OverlayKind.GpuMismatch;
            return;
        }

        await RunInstallAsync(_pendingOperation).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ConfirmGpuMismatchAsync()
    {
        Overlay = OverlayKind.None;
        _log.Warn($"User confirmed a package that does not match the detected GPU: {SelectedPackage.FolderName()}.");
        await RunInstallAsync(_pendingOperation).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RepairAsync() => await RunInstallAsync(InstallOperation.Repair).ConfigureAwait(true);

    private async Task RunInstallAsync(InstallOperation operation)
    {
        if (IsBusy)
        {
            return;
        }

        if (_processes.IsGameRunning(Location, out var processName))
        {
            await RefreshStatusAsync().ConfigureAwait(true);
            ShowFailure($"{Location.ProductLabel.ToUpperInvariant()} IS RUNNING",
                $"{Location.ProductLabel} is currently running. Please close {Location.ProductLabel} before installing DLSS files.",
                $"Running process: {processName}");
            return;
        }

        IsBusy = true;
        Overlay = OverlayKind.None;
        Content = MainContent.Installing;
        CurrentStep = 2;
        ProgressPercent = 0;
        ProgressTitle = operation == InstallOperation.Repair ? "Repairing DLSS 5" : "Installing DLSS 5";
        ProgressMessage = InstallStage.Validate.Message();
        UseStageRows(InstallStageInfo.Ordered.Select(stage => stage.Label()));

        _operationCts = new CancellationTokenSource();

        var progress = new Progress<InstallProgress>(update =>
        {
            ProgressPercent = Math.Clamp(update.Percent, 0, 100);
            ProgressMessage = update.Stage.Message();
            MarkStage(update.Stage);
        });

        try
        {
            var result = await _installer
                .InstallAsync(Location, SelectedPackage, operation, progress, _operationCts.Token)
                .ConfigureAwait(true);

            await RefreshStatusAsync().ConfigureAwait(true);

            if (result.Success)
            {
                foreach (var row in StageRows)
                {
                    row.Level = StatusLevel.Success;
                }

                ResultTitle = operation == InstallOperation.Repair
                    ? "DLSS 5 REPAIRED"
                    : "DLSS 5 INSTALLED";
                ResultSubtitle = Location.IsGenericGame
                    ? $"{Location.ProductLabel} is ready. This experimental install may not work in every game."
                    : "Your FiveM installation is ready.";
                Content = MainContent.Completed;
                CurrentStep = 3;
            }
            else if (result.Cancelled)
            {
                Content = MainContent.Dashboard;
                CurrentStep = 1;
                ShowToast(result.UserMessage ?? "Installation cancelled. Nothing was changed.");
            }
            else
            {
                Content = MainContent.Dashboard;
                CurrentStep = 1;
                ShowFailure(
                    operation == InstallOperation.Repair ? "REPAIR FAILED" : "INSTALLATION FAILED",
                    result.UserMessage ?? "The installation could not be completed.",
                    result.TechnicalDetail ?? string.Empty);
            }
        }
        catch (OperationCanceledException)
        {
            Content = MainContent.Dashboard;
            CurrentStep = 1;
            ShowToast("Installation cancelled. Nothing was changed.");
            await RefreshStatusAsync().ConfigureAwait(true);
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelOperation()
    {
        // Only honoured while the installer is still in its safe preparation phase.
        _operationCts?.Cancel();
    }

    [RelayCommand]
    private void ShowRestoreConfirm() => Overlay = OverlayKind.RestoreConfirm;

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (IsBusy)
        {
            return;
        }

        Overlay = OverlayKind.None;
        IsBusy = true;
        Content = MainContent.Installing;
        ProgressTitle = "Restoring original files";
        ProgressMessage = $"Restoring your previous {Location.ProductLabel} files...";
        ProgressPercent = 0;
        UseStageRows(RestoreStageInfo.Ordered.Select(stage => stage.Label()));

        var progress = new Progress<RestoreProgress>(update =>
        {
            ProgressPercent = Math.Clamp(update.Percent, 0, 100);
            ProgressMessage = update.Stage.Message();
            MarkStage(update.Stage);
        });

        try
        {
            var result = await _restore.RestoreOriginalFilesAsync(Location, progress).ConfigureAwait(true);

            await RefreshStatusAsync().ConfigureAwait(true);

            if (result.Success)
            {
                foreach (var row in StageRows)
                {
                    row.Level = StatusLevel.Success;
                }

                ResultTitle = "ORIGINAL FILES RESTORED";
                ResultSubtitle = $"Previous {Location.ProductLabel} files restored successfully.";
                Content = MainContent.Completed;
                CurrentStep = 3;
            }
            else
            {
                Content = MainContent.Dashboard;
                ShowFailure("RESTORE FAILED",
                    result.UserMessage ?? "Your previous files could not be restored.",
                    result.TechnicalDetail ?? string.Empty);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenInstallFolder()
    {
        if (!Location.IsValid)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Location.PluginsPath);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Location.PluginsPath}\"")
            {
                UseShellExecute = true
            });
            ShowToast("Installation folder opened.");
        }
        catch (Exception ex)
        {
            _log.Error("Install folder could not be opened.", ex);
            ShowToast("The installation folder could not be opened.");
        }
    }

    [RelayCommand]
    private void LaunchFiveM()
    {
        var launcher = Location.LauncherPath;

        if (string.IsNullOrWhiteSpace(launcher) || !File.Exists(launcher))
        {
            ShowToast($"No {Location.ProductLabel} executable was found to launch.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(launcher) { UseShellExecute = true });
            _log.Info($"{Location.ProductLabel} launched from the installer.");
        }
        catch (Exception ex)
        {
            _log.Error($"{Location.ProductLabel} could not be launched.", ex);
            ShowToast($"{Location.ProductLabel} could not be launched.");
        }
    }

    [RelayCommand]
    private void OpenLogFile()
    {
        try
        {
            if (!File.Exists(_log.LogFilePath))
            {
                ShowToast("No log file has been written yet.");
                return;
            }

            Process.Start(new ProcessStartInfo(_log.LogFilePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Error("Log file could not be opened.", ex);
            ShowToast("The log file could not be opened.");
        }
    }

    [RelayCommand]
    private void ShowAbout() => Overlay = OverlayKind.About;

    [RelayCommand]
    private void ShowAdvanced()
    {
        LogText = string.Join(Environment.NewLine, _log.SessionLines);
        Overlay = OverlayKind.Advanced;
    }

    [RelayCommand]
    private void CloseOverlay()
    {
        Overlay = OverlayKind.None;
        ShowErrorDetails = false;
    }

    /// Escape closes any overlay the user is free to walk away from. A download in
    /// flight is excluded so Escape cannot orphan a partly written update file.
    [RelayCommand(CanExecute = nameof(CanDismissOverlay))]
    private void DismissOverlay() => CloseOverlay();

    private bool CanDismissOverlay() => Overlay switch
    {
        OverlayKind.None => false,
        OverlayKind.UpdateDownload => UpdateReadyToRestart,
        _ => true
    };

    [RelayCommand]
    private void ToggleErrorDetails() => ShowErrorDetails = !ShowErrorDetails;

    [RelayCommand]
    private void BackToDashboard()
    {
        Content = MainContent.Dashboard;
        CurrentStep = 1;
        Overlay = OverlayKind.None;
    }

    [RelayCommand]
    private async Task RunDiagnosticsAsync()
    {
        DiagnosticsReport = "Running diagnostics...";
        DiagnosticsReport = await _diagnostics
            .RunAsync(Location, GpuInfo, SelectedPackage)
            .ConfigureAwait(true);
    }

    [RelayCommand]
    private void CopyDiagnostics() => CopyToClipboard(DiagnosticsReport, "Diagnostic report copied.");

    [RelayCommand]
    private void CopyLog() => CopyToClipboard(LogText, "Log copied.");

    // -------------------------------------------------------------- updates

    [RelayCommand]
    private async Task CheckForUpdatesAsync(bool userRequested)
    {
        if (userRequested)
        {
            UpdateCheckStatus = "Checking for updates...";
        }

        try
        {
            var result = await _updates.CheckAsync(userRequested).ConfigureAwait(true);
            ApplyUpdateResult(result, userRequested);
        }
        catch (Exception ex)
        {
            _log.Warn($"Update check error: {ex.Message}");
            UpdateCheckStatus = "Unable to check for updates right now.";
        }
    }

    [RelayCommand]
    private Task CheckForUpdatesManuallyAsync() => CheckForUpdatesAsync(userRequested: true);

    private void ApplyUpdateResult(UpdateCheckResult result, bool userRequested)
    {
        var state = _updateState.Load();
        UpdateCheckStatus = state.LastCheckedUtc is { } checkedAt
            ? $"Last checked {checkedAt.ToLocalTime():dddd, HH:mm}"
            : "Not checked yet";

        switch (result.Outcome)
        {
            case UpdateCheckOutcome.UpdateAvailable when result.Release is not null:
                _pendingRelease = result.Release;
                UpdateAvailable = true;
                UpdateVersionText = $"v{result.Release.Version}";
                UpdateNotes = result.Release.Notes;
                UpdateSummary = $"You are running {AppConstants.DisplayVersion}.";
                UpdateCheckStatus = $"Update {UpdateVersionText} is available.";

                if (userRequested)
                {
                    Overlay = OverlayKind.Update;
                }

                break;

            case UpdateCheckOutcome.UpToDate:
                UpdateAvailable = false;
                if (userRequested)
                {
                    UpdateCheckStatus = "You are running the latest version.";
                    ShowToast("You are running the latest version.");
                }

                break;

            case UpdateCheckOutcome.Skipped:
                UpdateAvailable = false;
                break;

            default:
                UpdateAvailable = false;
                if (userRequested && !string.IsNullOrWhiteSpace(result.Message))
                {
                    UpdateCheckStatus = result.Message!;
                    ShowToast(result.Message!);
                }

                break;
        }
    }

    [RelayCommand]
    private void ViewUpdate() => Overlay = OverlayKind.Update;

    [RelayCommand]
    private void LaterUpdate()
    {
        // Deliberately not a permanent skip: the banner returns on a later check.
        Overlay = OverlayKind.None;
    }

    [RelayCommand]
    private void SkipUpdateVersion()
    {
        if (_pendingRelease is null)
        {
            return;
        }

        _updateState.SkipVersion(_pendingRelease.Version);
        UpdateAvailable = false;
        Overlay = OverlayKind.None;
        ShowToast($"Version {_pendingRelease.Version} will be skipped.");
    }

    [RelayCommand]
    private async Task UpdateNowAsync()
    {
        if (_pendingRelease is null)
        {
            return;
        }

        if (IsBusy)
        {
            ShowToast("Downloading an application update must wait until the current operation is finished.");
            return;
        }

        Overlay = OverlayKind.UpdateDownload;
        UpdateReadyToRestart = false;
        DownloadPercent = 0;
        DownloadStage = $"Downloading {UpdateVersionText}";
        DownloadDetail = string.Empty;

        var progress = new Progress<DownloadProgress>(update =>
        {
            DownloadPercent = update.Percent ?? 0;
            DownloadDetail = update.TotalBytes is > 0
                ? $"{Megabytes(update.BytesReceived)} / {Megabytes(update.TotalBytes!.Value)}  ·  {Megabytes((long)update.BytesPerSecond)}/s"
                : $"{Megabytes(update.BytesReceived)} downloaded";
        });

        try
        {
            var result = await _updateApply
                .DownloadAndVerifyAsync(_pendingRelease, progress)
                .ConfigureAwait(true);

            if (!result.Success || result.FilePath is null)
            {
                Overlay = OverlayKind.None;
                ShowFailure("UPDATE VERIFICATION FAILED",
                    result.Message ?? "The downloaded update could not be verified.",
                    "The update was deleted and nothing was installed.");
                return;
            }

            DownloadStage = "Update ready";
            DownloadDetail = "BMTB will restart to finish updating.";
            _verifiedUpdatePath = result.FilePath;
            UpdateReadyToRestart = true;
        }
        catch (Exception ex)
        {
            _log.Error("Update download failed.", ex);
            Overlay = OverlayKind.None;
            ShowFailure("UPDATE FAILED", "The update could not be downloaded.", ex.ToString());
        }
    }

    [RelayCommand]
    private void RestartAndUpdate()
    {
        if (string.IsNullOrWhiteSpace(_verifiedUpdatePath))
        {
            return;
        }

        if (_updateApply.LaunchUpdater(_verifiedUpdatePath!))
        {
            Application.Current.Shutdown();
        }
        else
        {
            ShowFailure("UPDATE FAILED",
                "The update helper could not be started.",
                "Your current version is unchanged.");
        }
    }

    // --------------------------------------------------------- debug panel

    [RelayCommand]
    private async Task SimulateGpuAsync(string? name)
    {
#if DEBUG
        _gpu.SimulatedGpuName = string.IsNullOrWhiteSpace(name) ? null : name;
        PackageChosenManually = false;
        var gpu = await _gpu.DetectAsync().ConfigureAwait(true);
        ApplyGpu(gpu);
        await RefreshStatusAsync().ConfigureAwait(true);
        ShowToast($"Simulated GPU: {name ?? "real hardware"}");
#else
        await Task.CompletedTask;
#endif
    }

    [RelayCommand]
    private void SimulateInstallFailure()
    {
#if DEBUG
        _installer.DebugFailAfterFileCount = _installer.DebugFailAfterFileCount is null ? 5 : null;
        ShowToast(_installer.DebugFailAfterFileCount is null
            ? "Failure injection disabled."
            : "Next install will fail after 5 files.");
#endif
    }

    [RelayCommand]
    private async Task UseFakeFiveMAsync()
    {
#if DEBUG
        var fixture = FiveMDetectionService.FindDeveloperFixture();

        if (fixture is null)
        {
            ShowToast("TestData\\FakeFiveM\\FiveM.app was not found.");
            return;
        }

        ApplyLocation(_fiveM.Validate(fixture, FiveMLocationSource.DeveloperFixture), announce: true);
        await RefreshStatusAsync().ConfigureAwait(true);
#else
        await Task.CompletedTask;
#endif
    }

    [RelayCommand]
    private async Task ResetFakeFiveMAsync()
    {
#if DEBUG
        var root = DevFixture.Recreate(_log);
        ApplyLocation(_fiveM.Validate(root, FiveMLocationSource.DeveloperFixture), announce: false);
        await RefreshStatusAsync().ConfigureAwait(true);
        ShowToast("Fake FiveM fixture reset.");
#else
        await Task.CompletedTask;
#endif
    }

    [RelayCommand]
    private void OpenFakeFiveM()
    {
#if DEBUG
        var fixture = FiveMDetectionService.FindDeveloperFixture();

        if (fixture is null)
        {
            ShowToast("TestData\\FakeFiveM\\FiveM.app was not found.");
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{fixture}\"") { UseShellExecute = true });
#endif
    }

    [RelayCommand]
    private async Task SimulateUpdateStateAsync(string? mode)
    {
#if DEBUG
        if (!Enum.TryParse<UpdateSimulation>(mode, ignoreCase: true, out var simulation))
        {
            simulation = UpdateSimulation.Off;
        }

        _updates.Simulation = simulation;

        var state = _updateState.Load();
        state.LastCheckedUtc = null;
        state.IgnoredVersion = null;
        state.RateLimitResetUtc = null;
        _updateState.Save(state);

        await CheckForUpdatesAsync(userRequested: true).ConfigureAwait(true);
#else
        await Task.CompletedTask;
#endif
    }

    // ------------------------------------------------------------- helpers

    private void ShowFailure(string title, string message, string details)
    {
        ErrorTitle = title;
        ErrorMessage = message;
        ErrorDetails = details;
        ShowErrorDetails = false;
        Overlay = OverlayKind.Error;
    }

    /// Install and restore show different checklists on the same progress screen.
    private void UseStageRows(IEnumerable<string> labels)
    {
        StageRows.Clear();
        foreach (var label in labels)
        {
            StageRows.Add(new StageRow(label));
        }
    }

    private void MarkStage(InstallStage stage) => MarkStage(Array.IndexOf(InstallStageInfo.Ordered, stage));

    private void MarkStage(RestoreStage stage) => MarkStage(Array.IndexOf(RestoreStageInfo.Ordered, stage));

    private void MarkStage(int index)
    {
        for (var i = 0; i < StageRows.Count; i++)
        {
            StageRows[i].Level = i < index
                ? StatusLevel.Success
                : i == index
                    ? StatusLevel.Working
                    : StatusLevel.Neutral;
        }
    }

    private void CopyToClipboard(string text, string confirmation)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            ShowToast(confirmation);
        }
        catch (Exception ex)
        {
            _log.Warn($"Clipboard copy failed: {ex.Message}");
            ShowToast("Windows would not allow copying right now.");
        }
    }

    private static string Megabytes(long bytes) => $"{bytes / 1024d / 1024d:0.#} MB";

    private CancellationTokenSource? _toastCts;

    private void ShowToast(string message)
    {
        ToastMessage = message;
        ToastVisible = true;

        _toastCts?.Cancel();
        _toastCts?.Dispose();
        _toastCts = new CancellationTokenSource();
        var token = _toastCts.Token;

        _ = Task.Delay(TimeSpan.FromSeconds(4), token).ContinueWith(_ =>
        {
            if (!token.IsCancellationRequested)
            {
                ToastVisible = false;
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    partial void OnSelectedPackageChanged(DlssPackageType value) => SyncPackageOptions();
}
