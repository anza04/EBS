using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;

namespace Ebm.Desktop.ViewModels.Matches;

/// <summary>Clutch time (docs/MATCH_ENGINE.md §12.2): the banner, the court slowing down and the user's clutch call.</summary>
public sealed partial class MatchCenterViewModel
{
    private MatchSimulation? _clutchSim;
    private bool _clutchSlowed;

    /// <summary>The last two minutes of the fourth quarter or an overtime, margin within five.</summary>
    [ObservableProperty]
    private bool _isClutch;

    /// <summary>"Coach's choice" (no go-to player), then the managed side's players who have not fouled out.</summary>
    [ObservableProperty]
    private IReadOnlyList<Option<PlayerId>> _clutchPlayers = [];

    [ObservableProperty]
    private PlayerId? _clutchPlayer;

    [ObservableProperty]
    private ClutchPlay? _selectedClutchPlay = ClutchPlay.Auto;

    public IReadOnlyList<Option<ClutchPlay>> ClutchPlays { get; } =
    [
        new(ClutchPlay.Auto, "Coach's choice"),
        new(ClutchPlay.Isolation, "Isolation"),
        new(ClutchPlay.PickAndRoll, "Pick and roll"),
        new(ClutchPlay.CornerThree, "Corner three"),
        new(ClutchPlay.DrawFoul, "Draw a foul"),
    ];

    [RelayCommand]
    private Task SetClutchCallAsync() => Intervene((sim, side) =>
    {
        var play = SelectedClutchPlay ?? ClutchPlay.Auto;
        sim.SetClutchCall(side, ClutchPlayer, play);
        var who = ClutchPlayer is { } id ? sim.Lines(side).FirstOrDefault(l => l.Player.Id == id)?.Player.FullName : null;
        var what = ClutchPlays.First(p => p.Id == play).Name.ToLowerInvariant();
        return $"Clutch call: {(who is null ? "coach's choice of shooter" : who)}, {what}.";
    });

    /// <summary>Raises the banner and slows the court once when clutch time starts; keeps the go-to list current.</summary>
    private void UpdateClutch(MatchSimulation sim)
    {
        if (!ReferenceEquals(_clutchSim, sim))
        {
            _clutchSim = sim;
            _clutchSlowed = false;
            ClutchPlayer = null;
            SelectedClutchPlay = ClutchPlay.Auto;
        }

        var clutch = sim.IsClutchTime;
        if (clutch && !_clutchSlowed)
        {
            _clutchSlowed = true;
            if (CourtSpeed > 0.5)
            {
                CourtSpeed = 0.5;
            }

            Message = "Clutch time!";
            IsError = false;
        }

        IsClutch = clutch;
        IReadOnlyList<Option<PlayerId>> players = ManagedTeam is { } side
            ? [new(null, "Coach's choice"), .. sim.Lines(side).Where(l => !l.FouledOut).Select(l => new Option<PlayerId>(l.Player.Id, l.Player.FullName))]
            : [];
        if (!players.Select(p => p.Id).SequenceEqual(ClutchPlayers.Select(p => p.Id)))
        {
            ClutchPlayers = players;
        }
    }
}
