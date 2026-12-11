using Ebm.Domain.Matches.Simulation;

namespace Ebm.Tests.Unit.Matches;

/// <summary>Momentum and the crowd (docs/MATCH_ENGINE.md §12.1).</summary>
public sealed class MatchMomentumTests
{
    private static MatchSetup Setup(int seed, int homeQuality = 60, int awayQuality = 60) =>
        new(SimulationTeams.Team("Home", homeQuality, seed), SimulationTeams.Team("Away", awayQuality, seed + 7), seed);

    [Fact]
    public void Momentum_stays_between_minus_one_and_one_and_swings_both_ways()
    {
        var (min, max) = (0.0, 0.0);
        for (var seed = 0; seed < 20; seed++)
        {
            var sim = new MatchSimulation(Setup(seed));
            while (!sim.IsFinished)
            {
                sim.Step();
                Assert.InRange(sim.Momentum, -1, 1);
                (min, max) = (Math.Min(min, sim.Momentum), Math.Max(max, sim.Momentum));
            }
        }

        Assert.True(max > 0.2, "The home side gets the momentum at times.");
        Assert.True(min < -0.2, "The visitors get the momentum at times.");
    }

    [Fact]
    public void A_home_ten_nil_run_sets_the_crowd_on_fire()
    {
        var fired = 0;
        for (var seed = 0; seed < 40; seed++)
        {
            var sim = new MatchSimulation(Setup(seed, homeQuality: 70, awayQuality: 50));
            while (!sim.IsFinished)
            {
                var events = sim.Step();
                if (events.Any(e => e.Kind == MatchEventKind.Highlight && e.Text.Contains("crowd is on fire", StringComparison.Ordinal)))
                {
                    fired++;
                    Assert.True(sim.CrowdOnFire);
                    break;
                }
            }
        }

        Assert.True(fired > 0, "A strong home side goes on a 10–0 run in some of 40 games.");
    }

    [Fact]
    public void The_crowd_never_fires_at_a_neutral_venue()
    {
        for (var seed = 0; seed < 20; seed++)
        {
            var sim = new MatchSimulation(Setup(seed, homeQuality: 70, awayQuality: 50) with { NeutralVenue = true });
            while (!sim.IsFinished)
            {
                sim.Step();
                Assert.False(sim.CrowdOnFire);
            }
        }
    }

    [Fact]
    public void A_timeout_cuts_the_momentum_against_the_side_that_calls_it()
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var sim = new MatchSimulation(Setup(seed, homeQuality: 50, awayQuality: 70), SimulationMode.Live);
            sim.SetAutomatic(TeamSide.Home, false);
            while (!sim.IsFinished)
            {
                sim.Step();
                if (sim.Momentum < -0.2 && sim.TimeoutsLeft(TeamSide.Home) > 0 && !sim.IsFinished)
                {
                    var before = sim.Momentum;
                    sim.CallTimeout(TeamSide.Home);
                    Assert.Equal(before * 0.4, sim.Momentum, 9);
                    return;
                }
            }
        }

        Assert.Fail("The visitors never got the momentum in 40 games.");
    }
}
