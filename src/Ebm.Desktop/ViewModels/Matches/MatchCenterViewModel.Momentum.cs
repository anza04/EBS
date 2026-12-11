using CommunityToolkit.Mvvm.ComponentModel;
using Ebm.Domain.Matches.Simulation;

namespace Ebm.Desktop.ViewModels.Matches;

/// <summary>The momentum meter under the scoreboard (docs/MATCH_ENGINE.md §12.1).</summary>
public sealed partial class MatchCenterViewModel
{
    /// <summary>Home share of the momentum, 0–100 (0 when the visitors have it).</summary>
    [ObservableProperty]
    private double _momentumHome;

    /// <summary>Away share of the momentum, 0–100 (0 when the home side has it).</summary>
    [ObservableProperty]
    private double _momentumAway;

    [ObservableProperty]
    private string _momentumText = string.Empty;

    private void UpdateMomentum(MatchSimulation sim)
    {
        var m = sim.Momentum;
        MomentumHome = Math.Max(0, m) * 100;
        MomentumAway = Math.Max(0, -m) * 100;
        MomentumText = sim.CrowdOnFire
            ? "The crowd is on fire!"
            : Math.Abs(m) < 0.1
                ? "Momentum: even"
                : $"Momentum: {(m > 0 ? sim.TeamName(TeamSide.Home) : sim.TeamName(TeamSide.Away))}";
    }

    private void ClearMomentum()
    {
        MomentumHome = MomentumAway = 0;
        MomentumText = string.Empty;
    }
}
