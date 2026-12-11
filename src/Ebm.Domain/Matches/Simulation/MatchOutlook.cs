using Ebm.Domain.Players;
using Ebm.Domain.Players.Ratings;

namespace Ebm.Domain.Matches.Simulation;

/// <summary>A team's best player for the pre-game card, with his rating and form today.</summary>
public sealed record KeyPlayer(Player Player, int Overall, double Form);

/// <summary>
/// The pre-game outlook (docs/MATCH_ENGINE.md §12.6): the key matchup and the bookmakers' view. Team strength is the
/// mean rating of the core rotation (starters weigh double) moved by player form, chemistry and the home court;
/// the home win chance is a logistic of the strength gap.
/// </summary>
public sealed record MatchOutlook(double HomeWinChance, KeyPlayer? HomeStar, KeyPlayer? AwayStar)
{
    /// <summary>Bookmakers' margin on the decimal odds.</summary>
    public const double Margin = 0.94;

    public double HomeOdds => Odds(HomeWinChance);

    public double AwayOdds => Odds(1 - HomeWinChance);

    public static MatchOutlook Of(TeamSheet home, TeamSheet away, DateOnly date, bool neutral, PlayerRatingCalculator? calculator = null)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);
        calculator ??= PlayerRatingCalculator.Default;
        var (h, hStar) = Strength(home, date, calculator);
        var (a, aStar) = Strength(away, date, calculator);
        var gap = h - a + (neutral ? 0 : 2.0);
        return new MatchOutlook(1 / (1 + Math.Exp(-gap / 3.5)), hStar, aStar);
    }

    private static double Odds(double chance) => Math.Round(Math.Max(1.01, Margin / Math.Clamp(chance, 0.01, 0.99)), 2);

    private static (double Strength, KeyPlayer? Star) Strength(TeamSheet sheet, DateOnly date, PlayerRatingCalculator calculator)
    {
        var core = sheet.Core.Select(p => (
                Weight: p.StartingPosition is null ? 1.0 : 2.0,
                Key: new KeyPlayer(p.Player, calculator.Evaluate(p.Player).Overall, PlayerForm.Trend(p.Player, date))))
            .ToList();
        if (core.Count == 0)
        {
            return (0, null);
        }

        var strength = core.Sum(c => c.Weight * (c.Key.Overall + (0.5 * c.Key.Form))) / core.Sum(c => c.Weight);
        return (strength + (4 * sheet.Chemistry), core.MaxBy(c => c.Key.Overall + (0.5 * c.Key.Form)).Key);
    }
}
