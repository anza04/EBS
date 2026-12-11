using Ebm.Domain.Scouting;

namespace Ebm.Domain.Players;

/// <summary>
/// How well a player plays compared with his ratings (docs/MATCH_ENGINE.md §11), in attribute points. Three layers add up:
/// <list type="bullet">
/// <item>the <b>season</b>: one value per player and season, sometimes a breakout season well above his level;</item>
/// <item>the <b>streak</b>: a hot or cold spell that drifts over a few weeks;</item>
/// <item>the <b>game</b>: the form of the day, drawn by the match engine, with rare big nights and off nights.</item>
/// </list>
/// Inconsistent players swing more; young players have wider seasons. Season and streak are derived from the player ID
/// and the date, so they need no storage and are the same in every simulation of the same day. The form is applied to
/// the skill attributes (every category but Physical) for one match.
/// </summary>
public static class PlayerForm
{
    /// <summary>Largest form, either way, of the season and streak together, and of the whole form of a match.</summary>
    public const double MaxTrend = 12;

    public const double MaxTotal = 18;

    /// <summary>Days between the streak's turning points; spells last about two to six weeks.</summary>
    public const int StreakDays = 14;

    /// <summary>Chance of a breakout season, and its extra form.</summary>
    public const double BreakoutChance = 0.08;

    /// <summary>Chance of a big night / an off night in a match.</summary>
    public const double BigNightChance = 0.04;

    public const double OffNightChance = 0.03;

    private const int SeasonSalt = 0x5EA50;
    private const int StreakSalt = 0x57EA4;

    /// <summary>0 for the most consistent player, 1 for the least.</summary>
    public static double Inconsistency(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return (100 - player.Attributes.Consistency) / 100.0;
    }

    /// <summary>The season of <paramref name="date"/>: seasons start on 1 July.</summary>
    public static int SeasonYear(DateOnly date) => date.Month >= 7 ? date.Year : date.Year - 1;

    /// <summary>The player's form for the whole season of <paramref name="date"/>.</summary>
    public static double Season(Player player, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(player);
        var year = SeasonYear(date);
        var random = new Random(ScoutingRules.StableSeed(player.Id.Value, Guid.Empty, (year * 101) + SeasonSalt));
        var spread = (2.0 + (player.AgeOn(date) <= 24 ? 1.5 : 0)) * (0.8 + (0.4 * Inconsistency(player)));
        var form = Normal(random) * spread;
        if (random.NextDouble() < BreakoutChance)
        {
            form += 4 + (4 * random.NextDouble());
        }

        return form;
    }

    /// <summary>The player's hot or cold spell on <paramref name="date"/>: smooth from one turning point to the next.</summary>
    public static double Streak(Player player, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(player);
        var spread = 3.0 * (0.7 + (0.6 * Inconsistency(player)));
        var knot = Math.DivRem(date.DayNumber, StreakDays, out var day);
        var t = day / (double)StreakDays;
        t = t * t * (3 - (2 * t)); // smoothstep: no sudden change of form from one day to the next
        return spread * (((1 - t) * Knot(player.Id, knot)) + (t * Knot(player.Id, knot + 1)));
    }

    /// <summary>Season and streak together: the form the player brings to a match on <paramref name="date"/>.</summary>
    public static double Trend(Player player, DateOnly date) =>
        Math.Clamp(Season(player, date) + Streak(player, date), -MaxTrend, MaxTrend);

    /// <summary>The form of the day, drawn by the match engine.</summary>
    public static double Game(Player player, Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var form = Normal(random) * (2.5 + (4.5 * Inconsistency(player)));
        var luck = random.NextDouble();
        if (luck < BigNightChance)
        {
            form += 7 + (5 * random.NextDouble());
        }
        else if (luck < BigNightChance + OffNightChance)
        {
            form -= 5 + (4 * random.NextDouble());
        }

        return form;
    }

    /// <summary>The attributes the player plays with: every skill attribute moved by <paramref name="form"/>, physical ones unchanged.</summary>
    public static PlayerAttributes Apply(PlayerAttributes attributes, double form)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        var shift = (int)Math.Round(Math.Clamp(form, -MaxTotal, MaxTotal));
        return shift == 0
            ? attributes
            : new PlayerAttributes(PlayerCatalog.Attributes.ToDictionary(
                a => a,
                a => PlayerCatalog.CategoryOf(a) == AttributeCategory.Physical
                    ? attributes[a]
                    : Math.Clamp(attributes[a] + shift, Player.MinRating, Player.MaxRating)));
    }

    /// <summary>Words for a form value, for the screens.</summary>
    public static string Describe(double form) => form switch
    {
        >= 6 => "on fire",
        >= 2.5 => "in form",
        > -2.5 => "steady",
        > -6 => "out of form",
        _ => "slumping",
    };

    private static double Knot(PlayerId playerId, int knot) =>
        Normal(new Random(ScoutingRules.StableSeed(playerId.Value, Guid.Empty, (knot * 7919) + StreakSalt)));

    private static double Normal(Random random)
    {
        var u1 = 1.0 - random.NextDouble();
        var u2 = random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
