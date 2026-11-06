using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

/// What the feature view models may ask of the main window: switch overlays,
/// report outcomes, and read or change the game folder being worked on.
public interface IShell
{
    OverlayKind Overlay { get; set; }

    /// True while an install, repair, or restore is writing game files.
    bool IsBusy { get; }

    FiveMLocation Location { get; }

    void ShowToast(string message);

    void ShowFailure(string title, string message, string details);

    /// Switches to another game folder and re-runs the dashboard checks for it.
    Task SelectLocationAsync(FiveMLocation location, bool announce);
}
