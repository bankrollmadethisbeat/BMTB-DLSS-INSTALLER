using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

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

/// The window shell and the dashboard: detection, health checks, install, repair, and
/// restore. The app updater and the game library live in their own view models.
public sealed partial class MainViewModel : ObservableObject, IShell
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

    private CancellationTokenSource? _operationCts;
    private FolderChangeWatcher? _pluginsWatcher;
    private InstallStatusKind? _lastStatusKind;
    private DlssPackageType _pendingPackage;
    private InstallOperation _pendingOperation = InstallOperation.Install;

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

        Updates = new UpdatesViewModel(this, log, updates, updateState, updateApply);
        Games = new GameLibraryViewModel(this, log, fiveM, status, library, manualGames);

        // Escape may only close the download overlay once the update is ready.
        Updates.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UpdatesViewModel.UpdateReadyToRestart))
            {
                DismissOverlayCommand.NotifyCanExecuteChanged();
            }
        };

        PackageOptions = new ObservableCollection<PackageOption>
        {
            new(DlssPackageType.Rtx20_30_40, "RTX 2060 · 3060 · 3080 · 4060 · 4070 · 4090 and similar"),
            new(DlssPackageType.Rtx50, "RTX 5060 · 5070 · 5070 Ti · 5080 · 5090")
        };

        UseStageRows(InstallStageInfo.Ordered.Select(stage => stage.Label()));
    }

    public UpdatesViewModel Updates { get; }

    public GameLibraryViewModel Games { get; }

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

    // ------------------------------------------------------------ constants

    public string AppTitle => IsDebugBuild
        ? AppConstants.AppName + " (Test)"
        : AppConstants.AppName;

    public string VersionLabel => AppConstants.DisplayVersion;

    public string VersionWithBuild => AppConstants.VersionWithBuild;

    public string Disclaimer => AppConstants.Disclaimer;

    public string LogFilePath => _log.LogFilePath;

    public bool IsDebugBuild => AppConstants.IsDebugBuild;

    public string BrowseButtonText => IsDebugBuild ? "Choose Game" : "Choose FiveM";

    // ------------------------------------------------------------- start-up

    public async Task InitializeAsync()
    {
        _log.Info($"{AppConstants.AppName} {AppConstants.VersionWithBuild} started.");

        await DetectEverythingAsync().ConfigureAwait(true);

        if (IsDebugBuild)
        {
            await Games.ScanGamesAsync().ConfigureAwait(true);
        }

        // HTTP is already async. Do not hop to a worker thread: the result
        // must update the dashboard banner on the UI thread. The window is
        // already visible, so GitHub latency never blocks first paint.
        await Updates.CheckForUpdatesAsync(userRequested: false).ConfigureAwait(true);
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
        Games.UpdateInstallMarks();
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
        await Games.ScanGamesAsync().ConfigureAwait(true);
    }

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
        OverlayKind.UpdateDownload => Updates.UpdateReadyToRestart,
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

    // ------------------------------------------------------------- helpers

    void IShell.ShowToast(string message) => ShowToast(message);

    void IShell.ShowFailure(string title, string message, string details) => ShowFailure(title, message, details);

    async Task IShell.SelectLocationAsync(FiveMLocation location, bool announce)
    {
        ApplyLocation(location, announce);
        await RefreshStatusAsync().ConfigureAwait(true);
    }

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
