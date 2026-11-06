using BMTB.FiveMDLSSInstaller.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BMTB.FiveMDLSSInstaller.ViewModels;

/// One line of the install progress checklist.
public sealed partial class StageRow : ObservableObject
{
    public StageRow(InstallStage stage)
    {
        Stage = stage;
        Label = stage.Label();
    }

    public InstallStage Stage { get; }

    public string Label { get; }

    [ObservableProperty]
    private StatusLevel _level = StatusLevel.Neutral;
}
