using System.Windows.Media;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

public sealed partial class GameOption : ObservableObject
{
    public GameOption(DiscoveredGame game)
    {
        Game = game;
        Title = game.DisplayName;
        LauncherName = game.LauncherName;
        PathDisplay = PathSafety.Shorten(game.Location.AppPath, 62);
        ExeDisplay = game.Location.GameExecutableName ?? string.Empty;
        IsManual = game.IsManual;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    [NotifyPropertyChangedFor(nameof(DisplayIcon))]
    private ImageSource? _icon;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLauncherIcon))]
    private ImageSource? _launcherIcon;

    [ObservableProperty]
    private bool _hasDlssInstalled;

    [ObservableProperty]
    private bool _isSelected;

    public DiscoveredGame Game { get; }

    public string Title { get; }

    public string LauncherName { get; }

    public string PathDisplay { get; }

    public string ExeDisplay { get; }

    public string LauncherInitial => string.IsNullOrWhiteSpace(LauncherName)
        ? "?"
        : char.ToUpperInvariant(LauncherName.Trim()[0]).ToString();

    public bool IsManual { get; }

    public bool HasIcon => Icon is not null;

    public ImageSource? DisplayIcon => Icon ?? Branding.MissingGameIcon;

    public bool HasLauncherIcon => LauncherIcon is not null;
}
