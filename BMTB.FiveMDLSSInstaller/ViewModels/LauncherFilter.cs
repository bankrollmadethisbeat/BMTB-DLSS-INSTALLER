using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

/// One chip above the test library grid. A null launcher means "All".
public sealed partial class LauncherFilter : ObservableObject
{
    public LauncherFilter(string? launcher, int count)
    {
        Launcher = launcher;
        Count = count;
    }

    public string? Launcher { get; }

    public string Label => Launcher ?? "All";

    public bool IsAll => Launcher is null;

    public int Count { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    private ImageSource? _icon;

    [ObservableProperty]
    private bool _isSelected;

    public bool HasIcon => Icon is not null;
}
