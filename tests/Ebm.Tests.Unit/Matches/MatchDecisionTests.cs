using Ebm.Domain.Common;
using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;

namespace Ebm.Tests.Unit.Matches;

/// <summary>Decision points for the managed side (docs/MATCH_ENGINE.md §12.8).</summary>
public sealed class MatchDecisionTests
{
    private static MatchSimulation Live(int seed, SimulationMode mode = SimulationMode.Live)
    {
        var sim = new MatchSimulation(
            new MatchSetup(SimulationTeams.Team("Home", 60, seed), SimulationTeams.Team("Away", 60, seed + 7), seed) { UsePlayerForm = false },
            mode);
        if (mode == SimulationMode.Live)
        {
            sim.SetAutomatic(TeamSide.Home, false);
        }

        return sim;
    }

    /// <summary>Plays live games answering every decision with <paramref name="answer"/>; returns the decisions met.</summary>
    private static List<MatchDecision> Play(int games, Func<MatchDecision, DecisionChoice?> answer)
    {
        var met = new List<MatchDecision>();
        for (var seed = 0; seed < games; seed++)
        {
            var sim = Live(seed);
            while (!sim.IsFinished)
            {
                while (sim.PendingDecision(TeamSide.Home) is { } d)
                {
                    met.Add(d);
                    if (answer(d) is { } choice)
                    {
                        sim.Decide(TeamSide.Home, choice);
                    }
                    else
                    {
                        sim.DismissDecision(TeamSide.Home);
                    }

                    Assert.NotEqual(d.Prompt, sim.PendingDecision(TeamSide.Home)?.Prompt);
                }

                sim.Step();
            }
        }

        return met;
    }

    [Fact]
    public void Live_games_raise_run_foul_and_late_game_decisions_each_once()
    {
        var met = Play(40, d => d.Options[0].Choice);
        Assert.Contains(met, d => d.Kind == DecisionKind.OpponentRun);
        Assert.Contains(met, d => d.Kind == DecisionKind.FoulTrouble && d.Player is not null);
        Assert.Contains(met, d => d.Kind is DecisionKind.LastPossession or DecisionKind.FoulToStopClock);
        Assert.All(met, d => Assert.NotEmpty(d.Options));
    }

    [Fact]
    public void Asking_and_letting_moments_pass_never_changes_the_game()
    {
        for (var seed = 0; seed < 5; seed++)
        {
            var plain = Live(seed);
            plain.RunToEnd();
            var asked = Live(seed);
            while (!asked.IsFinished)
            {
                asked.DismissDecision(TeamSide.Home);
                asked.Step();
            }

            Assert.Equal((plain.HomeScore, plain.AwayScore), (asked.HomeScore, asked.AwayScore));
        }
    }

    [Fact]
    public void Only_a_managed_side_in_a_live_match_is_asked()
    {
        var commentary = Live(3, SimulationMode.Commentary);
        var live = Live(3);
        while (!live.IsFinished)
        {
            Assert.Null(commentary.PendingDecision(TeamSide.Home));
            Assert.Null(live.PendingDecision(TeamSide.Away));
            commentary.Step();
            live.Step();
        }

        Assert.Throws<DomainValidationException>(() => live.Decide(TeamSide.Home, DecisionChoice.Timeout));
    }

    [Fact]
    public void A_timeout_against_a_run_spends_a_timeout_and_ends_the_run()
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var sim = Live(seed);
            while (!sim.IsFinished)
            {
                if (sim.PendingDecision(TeamSide.Home) is { Kind: DecisionKind.OpponentRun } d && d.Options.Any(o => o.Choice == DecisionChoice.Timeout))
                {
                    var before = sim.TimeoutsLeft(TeamSide.Home);
                    sim.Decide(TeamSide.Home, DecisionChoice.Timeout);
                    Assert.Equal(before - 1, sim.TimeoutsLeft(TeamSide.Home));
                    Assert.NotEqual(DecisionKind.OpponentRun, sim.PendingDecision(TeamSide.Home)?.Kind);
                    Assert.Equal(MatchEventKind.Highlight, sim.Events[^1].Kind);
                    return;
                }

                sim.DismissDecision(TeamSide.Home);
                sim.Step();
            }
        }

        Assert.Fail("No run decision with a timeout left in 40 games.");
    }

    /// <summary>Plays live games letting every moment pass until <paramref name="act"/> handles one; fails when none came.</summary>
    private static void FirstWhere(int games, Func<MatchSimulation, MatchDecision, bool> act)
    {
        for (var seed = 0; seed < games; seed++)
        {
            var sim = Live(seed);
            while (!sim.IsFinished)
            {
                if (sim.PendingDecision(TeamSide.Home) is { } d && act(sim, d))
                {
                    return;
                }

                sim.DismissDecision(TeamSide.Home);
                sim.Step();
            }
        }

        Assert.Fail($"No matching decision in {games} games.");
    }

    [Fact]
    public void Sitting_a_player_in_foul_trouble_takes_him_off() => FirstWhere(20, (sim, d) =>
    {
        if (d is not { Kind: DecisionKind.FoulTrouble, Player: { } id } || d.Options.All(o => o.Choice != DecisionChoice.SitPlayer))
        {
            return false;
        }

        sim.Decide(TeamSide.Home, DecisionChoice.SitPlayer);
        Assert.DoesNotContain(sim.OnCourt(TeamSide.Home), l => l.Player.Id == id);
        return true;
    });

    [Fact]
    public void Calling_the_last_play_sets_the_clutch_call() => FirstWhere(80, (sim, d) =>
    {
        if (d.Kind != DecisionKind.LastPossession)
        {
            return false;
        }

        sim.Decide(TeamSide.Home, DecisionChoice.DrawFoul);
        var (player, play) = sim.ClutchCall(TeamSide.Home);
        Assert.Equal(ClutchPlay.DrawFoul, play);
        Assert.NotNull(player);
        return true;
    });

    [Fact]
    public void A_draw_foul_call_gets_more_clutch_free_throws_than_a_corner_three_call()
    {
        static int FreeThrows(ClutchPlay play)
        {
            var total = 0;
            for (var seed = 0; seed < 60; seed++)
            {
                var sim = Live(seed);
                sim.SetClutchCall(TeamSide.Home, null, play);
                while (!sim.IsFinished)
                {
                    var clutch = sim.IsClutchTime;
                    var events = sim.Step();
                    total += clutch ? events.Count(e => e.Side == TeamSide.Home && e.Kind is MatchEventKind.FreeThrowMade or MatchEventKind.FreeThrowMissed) : 0;
                }
            }

            return total;
        }

        var drawFoul = FreeThrows(ClutchPlay.DrawFoul);
        var corner = FreeThrows(ClutchPlay.CornerThree);
        Assert.True(drawFoul > corner * 1.3, $"Draw foul {drawFoul} vs corner three {corner} free throws.");
    }
}
