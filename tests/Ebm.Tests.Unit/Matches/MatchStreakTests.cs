using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;

namespace Ebm.Tests.Unit.Matches;

/// <summary>Hot and cold shooters (docs/MATCH_ENGINE.md §12.3).</summary>
public sealed class MatchStreakTests
{
    private static MatchSetup Setup(int seed) =>
        new(SimulationTeams.Team("Home", 60, seed), SimulationTeams.Team("Away", 60, seed + 7), seed);

    [Fact]
    public void A_players_streak_matches_the_end_of_his_shot_sequence()
    {
        for (var seed = 0; seed < 20; seed++)
        {
            var result = new MatchSimulation(Setup(seed)).RunToEnd();
            foreach (var line in result.HomeLines.Concat(result.AwayLines).Where(l => l.Shots.Count > 0))
            {
                var last = line.Shots[^1].Made;
                var run = line.Shots.Reverse().TakeWhile(s => s.Made == last).Count();
                if (last)
                {
                    Assert.Equal(run, line.Streak);
                }
                else
                {
                    // A "stay calm" team talk (the engine's coach gives them too) resets cold streaks.
                    Assert.InRange(line.Streak, -run, 0);
                }

                Assert.Equal(line.Streak >= MatchSimulation.HotStreak, line.IsHot);
                Assert.Equal(line.Streak <= -MatchSimulation.ColdStreak, line.IsCold);
            }
        }
    }

    [Fact]
    public void Hot_and_cold_shooters_are_called_out_in_the_commentary()
    {
        var events = Enumerable.Range(0, 20).SelectMany(seed => new MatchSimulation(Setup(seed)).RunToEndAndEvents()).ToList();
        Assert.Contains(events, e => e.Kind == MatchEventKind.Highlight && e.Text.Contains("heating up", StringComparison.Ordinal));
        Assert.Contains(events, e => e.Kind == MatchEventKind.Highlight && e.Text.Contains("gone cold", StringComparison.Ordinal));
    }

    [Fact]
    public void Hot_shooters_make_more_of_their_next_shots()
    {
        var (hotMade, hotTaken, made, taken) = (0, 0, 0, 0);
        for (var seed = 0; seed < 60; seed++)
        {
            var streaks = new Dictionary<PlayerId, int>();
            foreach (var e in new MatchSimulation(Setup(seed)).RunToEndAndEvents())
            {
                if (e.Kind is not (MatchEventKind.FieldGoalMade or MatchEventKind.FieldGoalMissed) || e.Player is not { } id)
                {
                    continue;
                }

                var hit = e.Kind == MatchEventKind.FieldGoalMade;
                var streak = streaks.GetValueOrDefault(id);
                if (streak >= MatchSimulation.HotStreak)
                {
                    hotTaken++;
                    hotMade += hit ? 1 : 0;
                }

                taken++;
                made += hit ? 1 : 0;
                streaks[id] = hit ? Math.Max(streak, 0) + 1 : Math.Min(streak, 0) - 1;
            }
        }

        Assert.True(hotTaken > 100, $"Only {hotTaken} shots by hot shooters.");
        Assert.True((double)hotMade / hotTaken > (double)made / taken, $"Hot {hotMade}/{hotTaken} vs all {made}/{taken}.");
    }

    [Fact]
    public void A_stay_calm_team_talk_resets_cold_streaks()
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var sim = new MatchSimulation(Setup(seed), SimulationMode.Live);
            sim.SetAutomatic(TeamSide.Home, false);
            while (!sim.IsFinished)
            {
                sim.Step();
                if (sim.IsFinished || sim.TimeoutsLeft(TeamSide.Home) == 0 || !sim.Lines(TeamSide.Home).Any(l => l.IsCold))
                {
                    continue;
                }

                sim.CallTimeout(TeamSide.Home);
                Assert.True(sim.CanGiveTeamTalk(TeamSide.Home));
                sim.GiveTeamTalk(TeamSide.Home, TeamTalk.StayCalm);
                Assert.All(sim.Lines(TeamSide.Home), l => Assert.True(l.Streak >= 0));
                Assert.Equal(TeamTalk.StayCalm, sim.ActiveTalk(TeamSide.Home));
                Assert.False(sim.CanGiveTeamTalk(TeamSide.Home));
                return;
            }
        }

        Assert.Fail("No home player went cold in 40 games.");
    }
}

internal static class StreakTestExtensions
{
    public static IReadOnlyList<MatchEvent> RunToEndAndEvents(this MatchSimulation sim)
    {
        sim.RunToEnd();
        return sim.Events;
    }
}
