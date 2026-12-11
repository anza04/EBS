namespace Ebm.Domain.Matches;

/// <summary>
/// A player's game rating, 1–10 (docs/MATCH_ENGINE.md §12.5): Hollinger's game score against what his minutes would
/// give an average player, plus a little plus-minus. About 6 is an ordinary game, 8 a very good one, 9+ a star night.
/// </summary>
public static class GameRating
{
    /// <summary>The rating, rounded to a tenth; null for a player who did not play.</summary>
    public static double? Of(BoxScore box)
    {
        ArgumentNullException.ThrowIfNull(box);
        if (box.Minutes == 0 && box.OffensivePossessions == 0 && box.DefensivePossessions == 0)
        {
            return null;
        }

        var made = box.TwoPointMade + box.ThreePointMade;
        var attempted = box.TwoPointAttempted + box.ThreePointAttempted;
        var gameScore = box.Points + (0.4 * made) - (0.7 * attempted) - (0.4 * (box.FreeThrowAttempted - box.FreeThrowMade))
            + (0.7 * box.OffensiveRebounds) + (0.3 * box.DefensiveRebounds) + box.Steals + (0.7 * box.Assists) + (0.7 * box.Blocks)
            - (0.4 * box.PersonalFouls) - box.Turnovers;
        var rating = 5.5 + ((gameScore - (0.2 * box.Minutes)) / 5) + (box.PlusMinus / 25.0);
        return Math.Round(Math.Clamp(rating, 1, 10), 1);
    }

    /// <summary>The player of the game: the best rating, with half a point for being on the winning side.</summary>
    public static T? PlayerOfTheGame<T>(IEnumerable<T> home, IEnumerable<T> away, int homeScore, int awayScore, Func<T, BoxScore> box)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);
        ArgumentNullException.ThrowIfNull(box);
        double Score(T line, bool won) => Of(box(line)) is { } rating ? rating + (won ? 0.5 : 0) : 0;
        return home.Select(l => (Line: l, Score: Score(l, homeScore > awayScore)))
            .Concat(away.Select(l => (Line: l, Score: Score(l, awayScore > homeScore))))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Select(x => x.Line)
            .FirstOrDefault();
    }
}
