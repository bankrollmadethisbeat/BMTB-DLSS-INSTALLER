using System.Windows;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

/// Application self-update: the GitHub check, the update banner and dialog, and the
/// verified download that hands over to updater mode on restart.
public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly IShell _shell;
    private readonly LoggingService _log;
    private readonly GitHubUpdateService _updates;
    private readonly UpdateStateStore _updateState;
    private readonly UpdateApplyService _updateApply;

    private GitHubReleaseInfo? _pendingRelease;
    private string? _verifiedUpdatePath;

    public UpdatesViewModel(
        IShell shell,
        LoggingService log,
        GitHubUpdateService updates,
        UpdateStateStore updateState,
        UpdateApplyService updateApply)
    {
        _shell = shell;
        _log = log;
        _updates = updates;
        _updateState = updateState;
        _updateApply = updateApply;
    }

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
    private bool _updateReadyToRestart;

    public string UpdateChannel => UpdateConfig.UpdateChannel;

    [RelayCommand]
    public async Task CheckForUpdatesAsync(bool userRequested)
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
                    _shell.Overlay = OverlayKind.Update;
                }

                break;

            case UpdateCheckOutcome.UpToDate:
                UpdateAvailable = false;
                if (userRequested)
                {
                    UpdateCheckStatus = "You are running the latest version.";
                    _shell.ShowToast("You are running the latest version.");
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
                    _shell.ShowToast(result.Message!);
                }

                break;
        }
    }

    [RelayCommand]
    private void ViewUpdate() => _shell.Overlay = OverlayKind.Update;

    [RelayCommand]
    private void LaterUpdate()
    {
        // Deliberately not a permanent skip: the banner returns on a later check.
        _shell.Overlay = OverlayKind.None;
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
        _shell.Overlay = OverlayKind.None;
        _shell.ShowToast($"Version {_pendingRelease.Version} will be skipped.");
    }

    [RelayCommand]
    private async Task UpdateNowAsync()
    {
        if (_pendingRelease is null)
        {
            return;
        }

        if (_shell.IsBusy)
        {
            _shell.ShowToast("Downloading an application update must wait until the current operation is finished.");
            return;
        }

        _shell.Overlay = OverlayKind.UpdateDownload;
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
                _shell.Overlay = OverlayKind.None;
                _shell.ShowFailure("UPDATE VERIFICATION FAILED",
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
            _shell.Overlay = OverlayKind.None;
            _shell.ShowFailure("UPDATE FAILED", "The update could not be downloaded.", ex.ToString());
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
            _shell.ShowFailure("UPDATE FAILED",
                "The update helper could not be started.",
                "Your current version is unchanged.");
        }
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

    private static string Megabytes(long bytes) => $"{bytes / 1024d / 1024d:0.#} MB";
}
