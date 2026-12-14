using Ebm.Domain.Clubs;
using Ebm.Domain.Competitions.Engine;

namespace Ebm.Domain.Matches;

/// <summary>What a game means (docs/MATCH_ENGINE.md §12.9): a headline for the pre-game card and a reminder for the fourth-quarter commentary.</summary>
public sealed record MatchStake(string Headline, string Reminder);

/// <summary>A game already played in the same competition season, oldest first.</summary>
public sealed record PastGame(ClubId Home, ClubId Away, int HomeScore, int AwayScore, FixtureStage Stage, int Round)
{
    public bool Involves(ClubId club) => Home == club || Away == club;

    public bool Won(ClubId club) => club == Home ? HomeScore > AwayScore : AwayScore > HomeScore;

    public int Margin(ClubId club) => club == Home ? HomeScore - AwayScore : AwayScore - HomeScore;
}

/// <summary>Everything the stakes are read from.</summary>
public sealed record StakesContext(
    ClubId Home,
    ClubId Away,
    string HomeName,
    string AwayName,
    FixtureStage Stage,
    int Round,
    int GameNumber,
    IReadOnlyList<PastGame> Played)
{
    public string? HomeCity { get; init; }

    public string? AwayCity { get; init; }

    /// <summary>The current table (regular season or second phase); empty when there is none.</summary>
    public IReadOnlyList<StandingRow> Table { get; init; } = [];

    /// <summary>Last table position that reaches the playoffs (0 = no playoffs).</summary>
    public int PlayoffCut { get; init; }

    /// <summary>Series length of a playoff game (0 when unknown).</summary>
    public int BestOf { get; init; }
}

/// <summary>Reads the stakes of a game: knockout pressure, derbies, the table, revenge and streaks (at most three, most important first).</summary>
public static class MatchStakes
{
    public const int MaxStakes = 3;

    /// <summary>A loss by this many points makes the next meeting a revenge game.</summary>
    public const int RevengeMargin = 12;

    /// <summary>Wins or losses in a row worth a headline.</summary>
    public const int Streak = 4;

    public static IReadOnlyList<MatchStake> Of(StakesContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        List<MatchStake> stakes = [];
        Knockout(c, stakes);
        if (c.HomeCity is { Length: > 0 } city && string.Equals(city, c.AwayCity, StringComparison.OrdinalIgnoreCase))
        {
            stakes.Add(new($"City derby: bragging rights in {city}.", $"Bragging rights in {city} come down to this quarter."));
        }

        Table(c, stakes);
        Revenge(c, stakes);
        foreach (var (club, name) in new[] { (c.Home, c.HomeName), (c.Away, c.AwayName) })
        {
            var games = c.Played.Where(g => g.Involves(club)).Reverse().ToList();
            var won = games.Count > 0 && games[0].Won(club);
            var run = games.TakeWhile(g => g.Won(club) == won).Count();
            if (run >= Streak)
            {
                stakes.Add(won
                    ? new($"{name} have won {run} in a row.", $"{name} are chasing a {Ordinal(run + 1)} straight win.")
                    : new($"{name} have lost {run} straight.", $"{name} are desperate to end a {run}-game losing run."));
            }
        }

        return [.. stakes.Take(MaxStakes)];
    }

    private static void Knockout(StakesContext c, List<MatchStake> stakes)
    {
        switch (c.Stage)
        {
            case FixtureStage.PlayIn:
                stakes.Add(new("Play-in: win or go home.", "Win or go home: the season is on the line."));
                break;
            case FixtureStage.Playoffs:
                var series = c.Played.Where(g => g.Stage == FixtureStage.Playoffs && g.Round == c.Round && g.Involves(c.Home) && g.Involves(c.Away)).ToList();
                var (h, a) = (series.Count(g => g.Won(c.Home)), series.Count(g => g.Won(c.Away)));
                var need = c.BestOf > 0 ? (c.BestOf / 2) + 1 : 0;
                var game = $"Playoffs, game {series.Count + 1}";
                if (need > 0 && h == need - 1 && a == need - 1)
                {
                    stakes.Add(new($"{game}: winner takes the series.", "Winner takes the series."));
                }
                else if (need > 0 && Math.Max(h, a) == need - 1)
                {
                    var (lead, trail) = h > a ? (c.HomeName, c.AwayName) : (c.AwayName, c.HomeName);
                    stakes.Add(new($"{game}: {lead} can close out the series, {trail} face elimination.", $"{trail} are fighting to stay alive."));
                }
                else
                {
                    var state = h == a ? $"series tied {h}–{a}" : $"{(h > a ? c.HomeName : c.AwayName)} lead the series {Math.Max(h, a)}–{Math.Min(h, a)}";
                    stakes.Add(new($"{game}: {state}.", $"A big swing in the series: {state}."));
                }

                break;
            case FixtureStage.Cup:
                var first = c.GameNumber == 2
                    ? c.Played.LastOrDefault(g => g.Stage == FixtureStage.Cup && g.Round == c.Round && g.Home == c.Away && g.Away == c.Home)
                    : null;
                if (first is null)
                {
                    stakes.Add(new("Cup knockout: lose and you're out.", "One quarter from the next round of the cup."));
                }
                else
                {
                    var lead = first.Margin(c.Away);
                    var tie = lead == 0 ? "the tie is level" : $"{(lead > 0 ? c.AwayName : c.HomeName)} lead the tie by {Math.Abs(lead)}";
                    stakes.Add(new($"Cup second leg: {tie}.", $"Remember the first leg: {tie} on aggregate."));
                }

                break;
        }
    }

    private static void Table(StakesContext c, List<MatchStake> stakes)
    {
        var home = c.Table.FirstOrDefault(r => r.ClubId == c.Home);
        var away = c.Table.FirstOrDefault(r => r.ClubId == c.Away);
        if (home is null || away is null || home.Played == 0 || away.Played == 0)
        {
            return;
        }

        if (home.Position <= 2 && away.Position <= 2)
        {
            stakes.Add(new("Top of the table: first against second.", "First against second, and first place is up for grabs."));
            return;
        }

        if (c.PlayoffCut <= 0 || c.Table.FirstOrDefault(r => r.Position == c.PlayoffCut) is not { } cut)
        {
            return;
        }

        foreach (var (row, name) in new[] { (home, c.HomeName), (away, c.AwayName) })
        {
            var gap = row.Won - cut.Won;
            if (row.Position > c.PlayoffCut && gap >= -1)
            {
                stakes.Add(new($"Playoff race: {name} sit {Ordinal(row.Position)}, {(gap == 0 ? "level with" : "a win behind")} the last playoff place.", $"Every basket counts in {name}'s playoff chase."));
            }
            else if (row.Position <= c.PlayoffCut && row.Position >= c.PlayoffCut - 1 && c.Table.Any(r => r.Position == c.PlayoffCut + 1 && row.Won - r.Won <= 1))
            {
                stakes.Add(new($"Playoff race: {name} cling to {Ordinal(row.Position)} place.", $"{name} can't afford to slip out of the playoff places."));
            }
        }
    }

    private static void Revenge(StakesContext c, List<MatchStake> stakes)
    {
        if (c.Played.LastOrDefault(g => g.Involves(c.Home) && g.Involves(c.Away)) is not { } last)
        {
            return;
        }

        var loser = last.Won(c.Home) ? (Club: c.Away, Name: c.AwayName) : (Club: c.Home, Name: c.HomeName);
        var margin = -last.Margin(loser.Club);
        if (margin >= RevengeMargin)
        {
            stakes.Add(new($"Revenge game: {loser.Name} lost the last meeting by {margin}.", $"{loser.Name} want payback for that {margin}-point defeat."));
        }
    }

    private static string Ordinal(int n) => (n % 100) is 11 or 12 or 13 ? $"{n}th" : (n % 10) switch { 1 => $"{n}st", 2 => $"{n}nd", 3 => $"{n}rd", _ => $"{n}th" };
}
