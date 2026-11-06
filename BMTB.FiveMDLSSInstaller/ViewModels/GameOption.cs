using System.Windows;
using System.Windows.Media;
using BMTB.FiveMDLSSInstaller.Models;
using BMTB.FiveMDLSSInstaller.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

public sealed partial class GameOption : ObservableObject
{
    /// Dark two-tone backdrops for games without banner art. Picked by name so a game
    /// keeps the same colour between runs.
    private static readonly (string From, string To)[] FallbackPalette =
    {
        ("#24466E", "#0E1A2A"), ("#45286B", "#170E26"), ("#6B2838", "#260E14"), ("#22604F", "#0C221C"),
        ("#6B5226", "#261D0E"), ("#245A6B", "#0E2026"), ("#4F6322", "#1C240C"), ("#63285C", "#240E21")
    };

    public GameOption(DiscoveredGame game)
    {
        Game = game;
        Title = game.DisplayName;
        LauncherName = game.LauncherName;
        PathDisplay = PathSafety.Shorten(game.Location.AppPath, 62);
        ExeDisplay = game.Location.GameExecutableName ?? string.Empty;
        IsManual = game.IsManual;
        Initials = MakeInitials(game.DisplayName);
        FallbackBrush = MakeFallbackBrush(game.DisplayName);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    [NotifyPropertyChangedFor(nameof(DisplayIcon))]
    private ImageSource? _icon;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBanner))]
    private ImageSource? _banner;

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

    public string Initials { get; }

    public Brush FallbackBrush { get; }

    public string LauncherInitial => string.IsNullOrWhiteSpace(LauncherName)
        ? "?"
        : char.ToUpperInvariant(LauncherName.Trim()[0]).ToString();

    public bool IsManual { get; }

    public bool HasIcon => Icon is not null;

    public bool HasBanner => Banner is not null;

    public ImageSource? DisplayIcon => Icon ?? Branding.MissingGameIcon;

    public bool HasLauncherIcon => LauncherIcon is not null;

    internal static string MakeInitials(string title)
    {
        var words = title
            .Split(new[] { ' ', '-', '_', '.', ':' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(word => char.IsLetterOrDigit(word[0]))
            .ToArray();

        return words.Length switch
        {
            0 => "?",
            1 => char.ToUpperInvariant(words[0][0]).ToString(),
            _ => string.Concat(char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[1][0]))
        };
    }

    private static Brush MakeFallbackBrush(string title)
    {
        var hash = 2166136261u;
        foreach (var c in title.ToLowerInvariant())
        {
            hash = (hash ^ c) * 16777619u;
        }

        var (from, to) = FallbackPalette[hash % (uint)FallbackPalette.Length];
        var brush = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(from),
            (Color)ColorConverter.ConvertFromString(to),
            new Point(0, 0),
            new Point(1, 1));
        brush.Freeze();
        return brush;
    }
}
