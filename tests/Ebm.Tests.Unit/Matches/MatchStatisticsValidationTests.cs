using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Tactics;
using Xunit.Abstractions;

namespace Ebm.Tests.Unit.Matches;

/// <summary>
/// Large-scale statistical validation of the engine (docs/MATCH_ENGINE.md §7): averages over many matches between
/// generated teams must fall in plausible European ranges.
/// </summary>
public sealed class MatchStatisticsValidationTests(ITestOutputHelper output)
{
    private const int Matches = 400;

    internal sealed record Averages(
        double Points,
        double Possessions,
        double TwoPct,
        double ThreePct,
        double FreeThrowPct,
        double ThreeShare,
        double FreeThrowAttempts,
        double Rebounds,
        double OffensiveRebounds,
        double Assists,
        double Turnovers,
        double Steals,
        double Blocks,
        double Fouls,
        double OvertimeShare,
        double TopScorerShare,
        double StarterMinutes,
        double HomeWins);

    internal static Averages Run(int matches, Func<int, MatchSetup> setup)
    {
        var results = Enumerable.Range(0, matches).Select(i => new MatchSimulation(setup(i)).RunToEnd()).ToList();
        var teams = results.SelectMany(r => new[] { r.Statistics(TeamSide.Home), r.Statistics(TeamSide.Away) }).ToList();
        double Avg(Func<Ebm.Domain.Matches.Simulation.TeamStatistics, double> f) => teams.Average(f);
        var lines = results.SelectMany(r => new[] { r.HomeLines, r.AwayLines }).ToList();
        return new Averages(
            Avg(t => t.Points),
            results.Average(r => r.Possessions / 2.0),
            teams.Sum(t => t.TwoPointMade) / (double)teams.Sum(t => t.TwoPointAttempted),
            teams.Sum(t => t.ThreePointMade) / (double)teams.Sum(t => t.ThreePointAttempted),
            teams.Sum(t => t.FreeThrowMade) / (double)teams.Sum(t => t.FreeThrowAttempted),
            teams.Sum(t => t.ThreePointAttempted) / (double)teams.Sum(t => t.FieldGoalsAttempted),
            Avg(t => t.FreeThrowAttempted),
            Avg(t => t.Rebounds),
            Avg(t => t.OffensiveRebounds),
            Avg(t => t.Assists),
            Avg(t => t.Turnovers),
            Avg(t => t.Steals),
            Avg(t => t.Blocks),
            Avg(t => t.PersonalFouls),
            results.Count(r => r.Overtimes > 0) / (double)results.Count,
            lines.Average(l => l.Max(p => p.Points) / (double)Math.Max(1, l.Sum(p => p.Points))),
            lines.Average(l => l.Where(p => p.IsStarter).Average(p => p.SecondsPlayed / 60)),
            results.Count(r => r.HomeScore > r.AwayScore) / (double)results.Count);
    }

    [Fact]
    public void Average_matches_produce_plausible_basketball_distributions()
    {
        var a = Run(Matches, i => new MatchSetup(SimulationTeams.Team("Home", 60, i * 2), SimulationTeams.Team("Away", 60, (i * 2) + 1), i));
        output.WriteLine(a.ToString());

        Assert.InRange(a.Points, 72, 88);
        Assert.InRange(a.Possessions, 68, 78);
        Assert.InRange(a.TwoPct, 0.48, 0.57);
        Assert.InRange(a.ThreePct, 0.32, 0.39);
        Assert.InRange(a.FreeThrowPct, 0.70, 0.80);
        Assert.InRange(a.ThreeShare, 0.32, 0.45);
        Assert.InRange(a.FreeThrowAttempts, 16, 26);
        Assert.InRange(a.Rebounds, 32, 40);
        Assert.InRange(a.OffensiveRebounds, 8, 13);
        Assert.InRange(a.Assists, 14, 21);
        Assert.InRange(a.Turnovers, 11, 16);
        Assert.InRange(a.Steals, 5, 9);
        Assert.InRange(a.Blocks, 1.5, 4.5);
        Assert.InRange(a.Fouls, 17, 24);
        Assert.InRange(a.OvertimeShare, 0.02, 0.12);
        Assert.InRange(a.TopScorerShare, 0.18, 0.35); // usage is spread, but a leading scorer exists
        Assert.InRange(a.StarterMinutes, 24, 33);
        Assert.InRange(a.HomeWins, 0.5, 0.65);
    }

    [Fact]
    public void Better_teams_win_most_games_without_winning_all()
    {
        var results = Enumerable.Range(0, 200)
            .Select(i => new MatchSimulation(new MatchSetup(SimulationTeams.Team("Strong", 70, i), SimulationTeams.Team("Weak", 55, i + 1000), i)).RunToEnd())
            .ToList();
        var wins = results.Count(r => r.HomeScore > r.AwayScore) / (double)results.Count;
        output.WriteLine($"Strong team wins {wins:P0}, margin {results.Average(r => r.HomeScore - r.AwayScore):F1}");
        Assert.InRange(wins, 0.8, 0.99);
    }

    [Fact]
    public void Player_form_makes_individual_games_less_predictable()
    {
        // The same two teams all season, one game every three days: only the seed, the date and the players' form change.
        var (home, away) = (SimulationTeams.Team("A", 60, 1), SimulationTeams.Team("B", 60, 2));
        double Spread(bool form)
        {
            var points = Enumerable.Range(0, 200).Select(i =>
            {
                var sim = new MatchSimulation(new MatchSetup(home, away, i) { UsePlayerForm = form, Date = new DateOnly(2026, 10, 1).AddDays(i * 3) });
                sim.RunToEnd();
                return sim.Lines(TeamSide.Home).Take(5).Select(l => (double)l.Points).ToList();
            }).ToList();

            // Mean, over the five starters, of the standard deviation of their points per game.
            return Enumerable.Range(0, 5).Average(p =>
            {
                var values = points.Select(g => g[p]).ToList();
                var mean = values.Average();
                return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Count);
            });
        }

        var (plain, withForm) = (Spread(false), Spread(true));
        output.WriteLine($"Points per game, standard deviation per starter: ratings only {plain:F2}, with form {withForm:F2}");
        Assert.True(withForm > plain * 1.1, $"{withForm:F2} vs {plain:F2}");
    }

    [Fact]
    public void Tactical_settings_change_the_game()
    {
        TeamTactics With(OffensiveSystem system, int tempo) => TeamTactics.Default with { OffensiveSystem = system, Offense = new OffensiveSettings { Tempo = tempo } };

        var slow = Run(150, i => new MatchSetup(SimulationTeams.Team("A", 60, i, With(OffensiveSystem.PostOriented, 1)), SimulationTeams.Team("B", 60, i + 1, With(OffensiveSystem.PostOriented, 1)), i) { UsePlayerForm = false });
        var fast = Run(150, i => new MatchSetup(SimulationTeams.Team("A", 60, i, With(OffensiveSystem.Transition, 5)), SimulationTeams.Team("B", 60, i + 1, With(OffensiveSystem.Transition, 5)), i) { UsePlayerForm = false });
        output.WriteLine($"slow {slow}\nfast {fast}");
        Assert.True(fast.Possessions > slow.Possessions + 8, "Tempo and transition must add possessions.");
        Assert.True(fast.Points > slow.Points + 8);

        var fiveOut = Run(150, i => new MatchSetup(SimulationTeams.Team("A", 60, i, With(OffensiveSystem.FiveOut, 3)), SimulationTeams.Team("B", 60, i + 1), i) { UsePlayerForm = false });
        var post = Run(150, i => new MatchSetup(SimulationTeams.Team("A", 60, i, With(OffensiveSystem.PostOriented, 3)), SimulationTeams.Team("B", 60, i + 1), i) { UsePlayerForm = false });
        output.WriteLine($"five-out {fiveOut}\npost {post}");
        Assert.True(fiveOut.ThreeShare > post.ThreeShare + 0.08, "Five-out must shoot more threes than a post offense.");

        // A full-court press forces turnovers.
        var press = Run(150, i => new MatchSetup(SimulationTeams.Team("A", 60, i), SimulationTeams.Team("B", 60, i + 1, TeamTactics.Default with { DefensiveSystem = DefensiveSystem.FullCourtPress }), i) { UsePlayerForm = false });
        var man = Run(150, i => new MatchSetup(SimulationTeams.Team("A", 60, i), SimulationTeams.Team("B", 60, i + 1), i) { UsePlayerForm = false });
        Assert.True(press.Turnovers > man.Turnovers + 1, $"press {press.Turnovers:F1} vs man {man.Turnovers:F1}");
    }
}
