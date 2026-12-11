using Ebm.Domain.Common;
using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;

namespace Ebm.Tests.Unit.Matches;

/// <summary>Clutch time and the user's clutch call (docs/MATCH_ENGINE.md §12.2).</summary>
public sealed class MatchClutchTests
{
    private static MatchSetup Setup(int seed) =>
        new(SimulationTeams.Team("Home", 60, seed), SimulationTeams.Team("Away", 60, seed + 7), seed) { UsePlayerForm = false };

    /// <summary>Plays live games with home managed and the given call; returns home field-goal attempts played in clutch time.</summary>
    private static List<(MatchEvent Event, PlayerId GoTo)> ClutchShots(int games, ClutchPlay play, bool goTo)
    {
        var shots = new List<(MatchEvent, PlayerId)>();
        for (var seed = 0; seed < games; seed++)
        {
            var sim = new MatchSimulation(Setup(seed), SimulationMode.Live);
            sim.SetAutomatic(TeamSide.Home, false);
            var star = sim.Lines(TeamSide.Home).First(l => l.IsStarter).Player.Id;
            sim.SetClutchCall(TeamSide.Home, goTo ? star : null, play);
            while (!sim.IsFinished)
            {
                var clutch = sim.IsClutchTime;
                var events = sim.Step();
                if (clutch)
                {
                    shots.AddRange(events
                        .Where(e => e.Side == TeamSide.Home && e.Kind is MatchEventKind.FieldGoalMade or MatchEventKind.FieldGoalMissed)
                        .Select(e => (e, star)));
                }
            }
        }

        return shots;
    }

    [Fact]
    public void The_go_to_player_takes_most_clutch_shots()
    {
        var shots = ClutchShots(80, ClutchPlay.Auto, goTo: true);
        Assert.True(shots.Count > 20, $"Only {shots.Count} clutch shots.");
        var share = (double)shots.Count(s => s.Event.Player == s.GoTo) / shots.Count;
        Assert.True(share > 0.6, $"Go-to share {share:P0}.");
    }

    [Fact]
    public void A_corner_three_call_gets_corner_threes_in_clutch_time()
    {
        var shots = ClutchShots(80, ClutchPlay.CornerThree, goTo: false);
        Assert.True(shots.Count > 20, $"Only {shots.Count} clutch shots.");
        var corner = (double)shots.Count(s => s.Event.Shot?.Zone is ShotZone.CornerThreeLeft or ShotZone.CornerThreeRight) / shots.Count;
        Assert.True(corner > 0.7, $"Corner-three share {corner:P0}.");
    }

    [Fact]
    public void Clutch_calls_need_a_live_match()
    {
        var sim = new MatchSimulation(Setup(1));
        Assert.Throws<DomainValidationException>(() => sim.SetClutchCall(TeamSide.Home, null, ClutchPlay.Isolation));
    }
}
