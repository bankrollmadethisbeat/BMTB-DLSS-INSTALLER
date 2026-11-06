namespace BMTB.FiveMDLSSInstaller.Services;

/// Raises <see cref="Changed"/> once a burst of file changes in a folder has settled.
/// A FiveM update rewrites many files in quick succession; one notification for the
/// whole burst avoids re-hashing the plugins folder dozens of times.
public sealed class FolderChangeWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _debounce;
    private readonly TimeSpan _quietPeriod;

    public FolderChangeWatcher(string folder, TimeSpan quietPeriod)
    {
        _quietPeriod = quietPeriod;
        _debounce = new Timer(_ => Changed?.Invoke(this, EventArgs.Empty));

        _watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
        };

        _watcher.Changed += OnActivity;
        _watcher.Created += OnActivity;
        _watcher.Deleted += OnActivity;
        _watcher.Renamed += OnActivity;
        _watcher.Error += (_, _) => Restart();
        _watcher.EnableRaisingEvents = true;
    }

    /// Raised on a thread-pool thread.
    public event EventHandler? Changed;

    public void Dispose()
    {
        _watcher.Dispose();
        _debounce.Dispose();
    }

    private void OnActivity(object sender, FileSystemEventArgs e)
    {
        if (e.Name?.EndsWith(BackupService.TempSuffix, StringComparison.OrdinalIgnoreCase) == true)
        {
            return;
        }

        _debounce.Change(_quietPeriod, Timeout.InfiniteTimeSpan);
    }

    /// The watcher's buffer can overflow during a large update; treat that as a change.
    private void Restart()
    {
        try
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
        }

        _debounce.Change(_quietPeriod, Timeout.InfiniteTimeSpan);
    }
}
