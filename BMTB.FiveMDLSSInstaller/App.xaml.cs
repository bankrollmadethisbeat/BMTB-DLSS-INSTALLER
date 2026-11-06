using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using BMTB.FiveMDLSSInstaller.Services;
using BMTB.FiveMDLSSInstaller.ViewModels;

namespace BMTB.FiveMDLSSInstaller;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\BMTB.FiveMDLSS5.Installer";
    private const string ActivateEventName = @"Local\BMTB.FiveMDLSS5.Installer.Activate";
    private const int AsfwAny = -1;

    private LoggingService? _log;
    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateRegistration;

    protected override void OnExit(ExitEventArgs e)
    {
        _activateRegistration?.Unregister(null);
        _activateEvent?.Dispose();

        if (_instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }

        base.OnExit(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _log = new LoggingService();

        // Updater mode: this executable was launched by the previous version to
        // replace it. No window is shown and FiveM files are never touched.
        var updateRequest = UpdaterMode.TryParse(e.Args);
        if (updateRequest is not null)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            UpdaterMode.Run(updateRequest, _log);
            Shutdown();
            return;
        }

        // Two copies writing to the same plugins folder would defeat the rollback snapshot.
        // The event is opened before the mutex check so a signal sent while the first
        // copy is still starting up stays set until that copy starts listening.
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var firstInstance);
        if (!firstInstance)
        {
            _instanceMutex.Dispose();
            _instanceMutex = null;

            // Only the process the user just launched may hand over foreground rights.
            AllowSetForegroundWindow(AsfwAny);
            _activateEvent.Set();
            _activateEvent.Dispose();
            _activateEvent = null;

            _log.Info("A second copy was started; the open window was brought to the front instead.");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            _log?.Error("Unhandled application error.", args.ExceptionObject as Exception);

        var viewModel = BuildViewModel(_log);
        var window = new MainWindow { DataContext = viewModel };
        MainWindow = window;
        window.Show();

        _activateRegistration = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, _) => Dispatcher.BeginInvoke(new Action(BringToFront)),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);

        _ = viewModel.InitializeAsync();
    }

    private void BringToFront()
    {
        if (MainWindow is not { } window)
        {
            return;
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Show();
        window.Activate();

        // Activate alone can leave the window behind others if Windows refuses the
        // focus change; a brief topmost flip still raises it.
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);

    private static MainViewModel BuildViewModel(LoggingService log)
    {
        var hash = new HashService();
        var payload = new PayloadService();
        var detection = new FiveMDetectionService(log);
        var gpu = new GpuDetectionService(log);
        var processes = new ProcessDetectionService(log);
        var backup = new BackupService(log, hash);
        var installer = new InstallerService(log, payload, backup, hash, detection, processes);
        var restore = new RestoreService(log, backup, processes, detection, payload, hash);
        var status = new InstallStatusService(log, hash, payload);
        var health = new HealthCheckService(detection, processes, backup, payload);
        var diagnostics = new DiagnosticsService(log, detection, processes, status, backup, payload);
        var updateState = new UpdateStateStore(log);
        var updates = new GitHubUpdateService(log, updateState);
        var verification = new UpdateVerificationService(log, hash);
        var library = new GameLibraryService(log, detection);
        var updateApply = new UpdateApplyService(log, updates, verification);
        var manualGames = new ManualGameStore(log);

        return new MainViewModel(
            log, detection, gpu, processes, payload, backup, installer, restore,
            status, health, diagnostics, updates, updateState, updateApply, library, manualGames);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.Error("Unexpected interface error.", e.Exception);

        MessageBox.Show(
            "Something went wrong inside the installer. Your game files were not changed by this error.\n\n" +
            $"Details were written to:\n{AppPaths.LogFile}",
            AppConstants.AppName,
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

        e.Handled = true;
    }
}
