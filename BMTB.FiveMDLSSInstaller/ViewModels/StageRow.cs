using BMTB.FiveMDLSSInstaller.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

/// One line of the checklist on the progress screen.
public sealed partial class StageRow : ObservableObject
{
    public StageRow(string label)
    {
        Label = label;
    }

    public StageRow(InstallStage stage) : this(stage.Label())
    {
    }

    public string Label { get; }

    [ObservableProperty]
    private StatusLevel _level = StatusLevel.Neutral;
}
