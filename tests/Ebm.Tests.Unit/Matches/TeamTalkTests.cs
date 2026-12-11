using Ebm.Domain.Common;
using Ebm.Domain.Matches.Simulation;

namespace Ebm.Tests.Unit.Matches;

/// <summary>Team talks in timeouts and between periods (docs/MATCH_ENGINE.md §12.4).</summary>
public sealed class TeamTalkTests
{
    private static MatchSimulation Live(int seed)
    {
        var sim = new MatchSimulation(
            new MatchSetup(SimulationTeams.Team("Home", 60, seed), SimulationTeams.Team("Away", 60, seed + 7), seed) { UsePlayerForm = false },
            SimulationMode.Live);
        sim.SetAutomatic(TeamSide.Home, false);
        sim.Step(); // tip-off
        return sim;
    }

    [Fact]
    public void A_talk_needs_a_timeout_or_a_break_between_periods()
    {
        var sim = Live(1);
        Assert.False(sim.CanGiveTeamTalk(TeamSide.Home));
        Assert.Throws<DomainValidationException>(() => sim.GiveTeamTalk(TeamSide.Home, TeamTalk.StayCalm));

        sim.CallTimeout(TeamSide.Home);
        Assert.True(sim.CanGiveTeamTalk(TeamSide.Home));
        sim.GiveTeamTalk(TeamSide.Home, TeamTalk.StayCalm);
        Assert.Equal(TeamTalk.StayCalm, sim.ActiveTalk(TeamSide.Home));
        Assert.False(sim.CanGiveTeamTalk(TeamSide.Home)); // one talk per timeout
        Assert.Contains(sim.TacticalNotes, n => n.Home && n.Text.StartsWith("Team talk: stay calm", StringComparison.Ordinal));

        sim.RunToEndOfPeriod();
        Assert.True(sim.CanGiveTeamTalk(TeamSide.Home));
        sim.GiveTeamTalk(TeamSide.Home, TeamTalk.GetAngry);
        Assert.Equal(TeamTalk.GetAngry, sim.ActiveTalk(TeamSide.Home));
        Assert.Equal(MatchEventKind.Highlight, sim.Events[^1].Kind);
    }

    [Fact]
    public void A_missed_chance_to_talk_closes_with_the_next_possession()
    {
        var sim = Live(2);
        sim.CallTimeout(TeamSide.Home);
        sim.Step();
        Assert.False(sim.CanGiveTeamTalk(TeamSide.Home));
    }

    [Fact]
    public void A_talk_wears_off_after_the_teams_own_possessions()
    {
        var sim = Live(3);
        sim.CallTimeout(TeamSide.Home);
        sim.GiveTeamTalk(TeamSide.Home, TeamTalk.PushPace);
        var steps = 0;
        while (sim.ActiveTalk(TeamSide.Home) is not null && !sim.IsFinished)
        {
            sim.Step();
            steps++;
        }

        Assert.InRange(steps, MatchSimulation.TalkPossessions, 4 * MatchSimulation.TalkPossessions);
    }

    [Fact]
    public void Lock_down_needs_an_opponent_and_takes_shots_away_from_him()
    {
        var sim = Live(4);
        sim.CallTimeout(TeamSide.Home);
        Assert.Throws<DomainValidationException>(() => sim.GiveTeamTalk(TeamSide.Home, TeamTalk.LockDown));
        var own = sim.OnCourt(TeamSide.Home)[0].Player.Id;
        Assert.Throws<DomainValidationException>(() => sim.GiveTeamTalk(TeamSide.Home, TeamTalk.LockDown, own));

        int Attempts(bool talk)
        {
            var total = 0;
            for (var seed = 0; seed < 80; seed++)
            {
                var game = Live(seed);
                var target = game.OnCourt(TeamSide.Away).MaxBy(l => l.Player.Attributes.ThreePoint + l.Player.Attributes.MidRange)!;
                game.CallTimeout(TeamSide.Home);
                if (talk)
                {
                    game.GiveTeamTalk(TeamSide.Home, TeamTalk.LockDown, target.Player.Id);
                }

                for (var i = 0; i < 16 && !game.IsFinished; i++)
                {
                    game.Step();
                }

                total += target.TwoPointAttempted + target.ThreePointAttempted;
            }

            return total;
        }

        var locked = Attempts(talk: true);
        var free = Attempts(talk: false);
        Assert.True(locked < free * 0.9, $"Locked down {locked} attempts, free {free}.");
    }

    [Fact]
    public void Pushing_the_pace_shortens_possessions()
    {
        double Seconds(bool talk)
        {
            var total = 0.0;
            for (var seed = 0; seed < 80; seed++)
            {
                var game = Live(seed);
                game.CallTimeout(TeamSide.Home);
                if (talk)
                {
                    game.GiveTeamTalk(TeamSide.Home, TeamTalk.PushPace);
                }

                var start = game.SecondsLeft;
                for (var i = 0; i < 16 && game.Period == 1; i++)
                {
                    game.Step();
                }

                total += start - (game.Period == 1 ? game.SecondsLeft : 0);
            }

            return total;
        }

        var pushed = Seconds(talk: true);
        var normal = Seconds(talk: false);
        Assert.True(pushed < normal, $"Pushed {pushed:0} s, normal {normal:0} s.");
    }

    [Fact]
    public void Talks_are_for_live_matches_only()
    {
        var sim = new MatchSimulation(new MatchSetup(SimulationTeams.Team("Home", 60, 9), SimulationTeams.Team("Away", 60, 16), 9));
        sim.RunToEndOfPeriod();
        Assert.False(sim.CanGiveTeamTalk(TeamSide.Home));
        Assert.Throws<DomainValidationException>(() => sim.GiveTeamTalk(TeamSide.Home, TeamTalk.StayCalm));
    }
}
