using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using BMTB.FiveMDLSSInstaller.ViewModels;
using Xunit;

namespace BMTB.FiveMDLSSInstaller.Tests;

/// WPF reports a binding to a missing property only as a trace message, so a renamed
/// or moved view-model member would silently blank part of the UI. This renders the
/// real window against the real view model and fails on any binding error.
public class ViewBindingTests
{
    [Fact]
    public void EveryScreenAndOverlayBindsToPropertiesThatExist()
    {
        var errors = RunOnStaThread(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), $"bmtb-bindings-{Guid.NewGuid():N}");
            var listener = new BindingErrorListener();

            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(listener);

            try
            {
                var app = Application.Current as App ?? new App();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                app.InitializeComponent();

                var viewModel = BuildViewModel(root);
                Populate(viewModel, root);

                var window = new MainWindow
                {
                    DataContext = viewModel,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };

                window.Show();

                // Views are swapped by visibility; force all of them on so every
                // item template is generated and every binding is attached.
                foreach (var view in Descendants(window).OfType<UserControl>())
                {
                    view.Visibility = Visibility.Visible;
                }

                foreach (var overlayHost in Descendants(window).OfType<Grid>().Where(g => g.Style is not null))
                {
                    overlayHost.Visibility = Visibility.Visible;
                }

                foreach (var content in Enum.GetValues<MainContent>())
                {
                    viewModel.Content = content;
                    foreach (var overlay in Enum.GetValues<OverlayKind>())
                    {
                        viewModel.Overlay = overlay;
                        Settle(window);
                    }
                }

                // Proves the listener sees errors at all, so a pass means something.
                var probe = new TextBlock { DataContext = viewModel };
                probe.SetBinding(TextBlock.TextProperty, "ProbePropertyThatDoesNotExist");
                Assert.Contains(listener.Errors, e => e.Contains("ProbePropertyThatDoesNotExist"));
                listener.Errors.RemoveAll(e => e.Contains("ProbePropertyThatDoesNotExist"));

                window.Close();
                return listener.Errors.ToArray();
            }
            finally
            {
                PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
                try
                {
                    Directory.Delete(root, recursive: true);
                }
                catch
                {
                }
            }
        });

        Assert.True(errors.Length == 0, "Binding errors:\n" + string.Join("\n", errors));
    }

    private static MainViewModel BuildViewModel(string root)
    {
        var log = new LoggingService(Path.Combine(root, "installer.log"));
        var hash = new HashService();
        var payload = new TestPayload();
        var detection = new FiveMDetectionService(log);
        var gpu = new GpuDetectionService(log);
        var processes = new ProcessDetectionService(log);
        var backup = new BackupService(log, hash, Path.Combine(root, "Backups"));
        var installer = new InstallerService(log, payload, backup, hash, detection, processes);
        var restore = new RestoreService(log, backup, processes, detection, payload, hash);
        var status = new InstallStatusService(log, hash, payload);
        var health = new HealthCheckService(detection, processes, backup, payload);
        var diagnostics = new DiagnosticsService(log, detection, processes, status, backup, payload);
        var updateState = new UpdateStateStore(log, Path.Combine(root, "update-state.json"));
        var updates = new GitHubUpdateService(log, updateState);
        var verification = new UpdateVerificationService(log, hash);
        var library = new GameLibraryService(log, detection);
        var updateApply = new UpdateApplyService(log, updates, verification);
        var manualGames = new ManualGameStore(log, Path.Combine(root, "settings.json"));

        return new MainViewModel(
            log, detection, gpu, processes, payload, backup, installer, restore,
            status, health, diagnostics, updates, updateState, updateApply, library, manualGames);
    }

    /// Item templates are only generated for collections that have items.
    private static void Populate(MainViewModel viewModel, string root)
    {
        viewModel.HealthItems.Add(new HealthCheckItem(HealthCheckKind.FiveM, "FiveM", "Detected", StatusLevel.Success));

        var game = new DiscoveredGame(
            "Test Game", DiscoveredGame.ManualLauncher, root,
            FiveMLocation.NotFound with { AppPath = root });
        var option = new GameOption(game) { IsSelected = true };
        viewModel.Games.GameOptions.Add(option);
        viewModel.Games.VisibleGameOptions.Add(option);
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;

            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static T RunOnStaThread<T>(Func<T> work)
    {
        T result = default!;
        ExceptionDispatchInfo? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }

    private sealed class BindingErrorListener : TraceListener
    {
        private string _pending = string.Empty;

        public List<string> Errors { get; } = new();

        public override void Write(string? message) => _pending += message;

        public override void WriteLine(string? message)
        {
            Errors.Add(_pending + message);
            _pending = string.Empty;
        }
    }
}
