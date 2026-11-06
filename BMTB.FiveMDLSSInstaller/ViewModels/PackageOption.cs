using BMTB.FiveMDLSSInstaller.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

/// A selectable package card in the picker.
public sealed partial class PackageOption : ObservableObject
{
    public PackageOption(DlssPackageType package, string supportedCards)
    {
        Package = package;
        Title = package.DisplayName();
        SupportedCards = supportedCards;
    }

    public DlssPackageType Package { get; }

    public string Title { get; }

    public string SupportedCards { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isRecommended;
}
