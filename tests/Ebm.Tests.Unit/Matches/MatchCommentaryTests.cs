using Ebm.Domain.Matches.Simulation;

namespace Ebm.Tests.Unit.Matches;

/// <summary>Storyline commentary (docs/MATCH_ENGINE.md §12): varied, deterministic, always naming the players.</summary>
public sealed class MatchCommentaryTests
{
    private static MatchSimulation Play(int seed)
    {
        var sim = new MatchSimulation(new MatchSetup(SimulationTeams.Team("Home", 60, seed), SimulationTeams.Team("Away", 60, seed + 7), seed));
        sim.RunToEnd();
        return sim;
    }

    [Fact]
    public void The_same_seed_gives_the_same_match_and_the_same_words()
    {
        var a = Play(42);
        var b = Play(42);
        Assert.Equal((a.HomeScore, a.AwayScore), (b.HomeScore, b.AwayScore));
        static IEnumerable<string> Box(MatchSimulation s) => s.Lines(TeamSide.Home).Concat(s.Lines(TeamSide.Away))
            .Select(l => $"{l.Player.FullName} {l.SecondsPlayed} {l.Points} {l.TwoPointAttempted} {l.ThreePointAttempted} {l.FreeThrowAttempted} "
                + $"{l.OffensiveRebounds} {l.DefensiveRebounds} {l.Assists} {l.Steals} {l.Blocks} {l.Turnovers} {l.PersonalFouls} {l.PlusMinus}");
        Assert.Equal(Box(a), Box(b));
        Assert.Equal(a.Events.Select(e => e.Text), b.Events.Select(e => e.Text));
    }

    [Fact]
    public void Made_shots_are_described_in_varied_words_naming_the_shooter()
    {
        var sim = Play(7);
        var names = sim.Lines(TeamSide.Home).Concat(sim.Lines(TeamSide.Away)).ToDictionary(l => l.Player.Id, l => l.Player.LastName);
        var made = sim.Events.Where(e => e.Kind == MatchEventKind.FieldGoalMade).ToList();
        Assert.NotEmpty(made);
        Assert.All(made, e => Assert.Contains(names[e.Player!.Value], e.Text, StringComparison.Ordinal));

        // The word right after the shooter's name is the verb.
        var verbs = made.Select(e => e.Text[(e.Text.IndexOf(names[e.Player!.Value], StringComparison.Ordinal) + names[e.Player!.Value].Length)..].TrimStart().Split(' ')[0])
            .Distinct(StringComparer.Ordinal)
            .Count();
        Assert.True(verbs >= 3, $"Only {verbs} different verbs.");
    }

    [Fact]
    public void Matches_have_storyline_highlights()
    {
        var games = Enumerable.Range(1, 10).Select(Play).ToList();
        Assert.All(games, g => Assert.Contains(g.Events, e => e.Kind == MatchEventKind.Highlight));
        Assert.Contains(games.SelectMany(g => g.Events), e => e.Kind == MatchEventKind.Highlight
            && (e.Text.Contains("take the lead", StringComparison.Ordinal) || e.Text.Contains("reaches", StringComparison.Ordinal)));
    }
}
