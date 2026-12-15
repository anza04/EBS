using System.Globalization;
using Ebm.Domain.Players;

namespace Ebm.Domain.Matches;

/// <summary>A point of a game plan (docs/MATCH_ENGINE.md §13): each one helps somewhere and costs something elsewhere.</summary>
public enum GamePlanFocus
{
    /// <summary>Shut down their best scorer for the whole game: he shoots less and worse, his teammates get more room.</summary>
    StopStar,

    /// <summary>Pack the paint: fewer and harder shots at the rim and in the post, more open threes.</summary>
    ProtectPaint,

    /// <summary>Run them off the three-point line: fewer and harder threes, more drives.</summary>
    RunOffThreeLine,

    /// <summary>Crash the offensive glass: more second chances, more fast breaks given up.</summary>
    CrashGlass,

    /// <summary>Push the pace: more fast breaks and quicker shots, a few more turnovers.</summary>
    PushTransition,
}

/// <summary>A team's plan for one game: up to <see cref="MaxFocuses"/> points; <see cref="Star"/> is the opponent to stop.</summary>
/// <param name="Power">How well the staff prepared it, 0.6–1.2 (<see cref="GamePlans.Power"/>).</param>
public sealed record GamePlan(IReadOnlyList<GamePlanFocus> Focuses, PlayerId? Star = null, double Power = 1)
{
    public const int MaxFocuses = 2;

    public static GamePlan None { get; } = new([]);

    public bool Has(GamePlanFocus focus) => Focuses.Contains(focus);

    public bool IsEmpty => Focuses.Count == 0;

    public GamePlan Validate()
    {
        if (Focuses.Count > MaxFocuses || Focuses.Distinct().Count() != Focuses.Count)
        {
            throw new Common.DomainValidationException($"A game plan has at most {MaxFocuses} different points.");
        }

        if (Has(GamePlanFocus.ProtectPaint) && Has(GamePlanFocus.RunOffThreeLine))
        {
            throw new Common.DomainValidationException("You cannot pack the paint and run them off the line at the same time.");
        }

        return Has(GamePlanFocus.StopStar) && Star is null
            ? throw new Common.DomainValidationException("Choose the player to stop.")
            : this;
    }
}

/// <summary>One opponent player in the scouting report.</summary>
public sealed record ScoutedPlayer(PlayerId Id, string Name, int Games, double Points, double ThreeAttempts);

/// <summary>What the opponent did in its games of the season (docs/MATCH_ENGINE.md §13.1).</summary>
/// <param name="ThreeShare">Share of field-goal attempts from three.</param>
/// <param name="TwoPointPct">Two-point field-goal percentage.</param>
public sealed record OpponentReport(
    string Club,
    int Games,
    double Points,
    double Allowed,
    double ThreeShare,
    double ThreePct,
    double TwoPointPct,
    double OffensiveRebounds,
    double FreeThrowAttempts,
    IReadOnlyList<ScoutedPlayer> Scorers)
{
    public ScoutedPlayer? Star => Scorers.FirstOrDefault();

    /// <summary>The best scorer's share of the team's points.</summary>
    public double StarShare => Star is { } s && Points > 0 ? s.Points / Points : 0;

    public IEnumerable<string> Lines()
    {
        var c = CultureInfo.CurrentCulture;
        if (Games == 0)
        {
            yield return $"{Club} have not played yet this season: the scouts have no games to go on.";
            yield break;
        }

        yield return string.Create(c, $"{Club}: {Points:0.0} points scored and {Allowed:0.0} allowed per game ({Games} games).");
        if (Star is { } star)
        {
            yield return string.Create(c, $"Go-to scorer: {star.Name}, {star.Points:0.0} points a game ({StarShare:P0} of their scoring).");
        }

        var style = ThreeShare >= GamePlans.HighThreeShare ? "live and die by the three" : ThreeShare <= GamePlans.LowThreeShare ? "attack the paint" : "mix inside and out";
        yield return string.Create(c, $"They {style}: {ThreeShare:P0} of their shots are threes ({ThreePct:P0} made); {TwoPointPct:P0} on twos.");
        yield return string.Create(c, $"{OffensiveRebounds:0.0} offensive rebounds and {FreeThrowAttempts:0.0} free throws a game.");
    }
}

/// <summary>How one point of the plan went.</summary>
public sealed record GamePlanVerdict(GamePlanFocus Focus, bool Worked, string Text);

/// <summary>Game plans: the assistant's recommendation, preparation strength and the post-game review. Pure.</summary>
public static class GamePlans
{
    public const double HighThreeShare = 0.42;

    public const double LowThreeShare = 0.34;

    /// <summary>A scorer with this share of the team's points is worth stopping.</summary>
    public const double StarShareToStop = 0.2;

    public const double OffensiveReboundsToCrash = 10;

    public static string Name(GamePlanFocus focus) => focus switch
    {
        GamePlanFocus.StopStar => "Stop their star",
        GamePlanFocus.ProtectPaint => "Protect the paint",
        GamePlanFocus.RunOffThreeLine => "Run them off the three-point line",
        GamePlanFocus.CrashGlass => "Crash the offensive glass",
        _ => "Push the pace",
    };

    public static string Detail(GamePlanFocus focus) => focus switch
    {
        GamePlanFocus.StopStar => "He shoots less and worse; his teammates get a little more room.",
        GamePlanFocus.ProtectPaint => "Fewer and harder shots inside; more open threes.",
        GamePlanFocus.RunOffThreeLine => "Fewer and harder threes; more drives to the rim.",
        GamePlanFocus.CrashGlass => "More offensive rebounds; more fast breaks against you.",
        _ => "More fast breaks and quick shots; a few more turnovers.",
    };

    /// <summary>The preparation's strength from the head coach's tactical knowledge: 0.6 (none) to 1.2 (100).</summary>
    public static double Power(int tacticalKnowledge) => 0.6 + (0.6 * Math.Clamp(tacticalKnowledge, 0, 100) / 100.0);

    /// <summary>
    /// The assistant's plan: stop a scorer who carries the team, then guard the zone they live in (threes or the paint),
    /// else crash the glass against a team that does not rebound, else push the pace.
    /// </summary>
    public static GamePlan Recommend(OpponentReport report, double power = 1)
    {
        ArgumentNullException.ThrowIfNull(report);
        List<GamePlanFocus> focuses = [];
        if (report.Games > 0 && report.StarShare >= StarShareToStop)
        {
            focuses.Add(GamePlanFocus.StopStar);
        }

        if (report.Games > 0 && report.ThreeShare >= HighThreeShare)
        {
            focuses.Add(GamePlanFocus.RunOffThreeLine);
        }
        else if (report.Games > 0 && report.ThreeShare <= LowThreeShare)
        {
            focuses.Add(GamePlanFocus.ProtectPaint);
        }

        if (focuses.Count < GamePlan.MaxFocuses)
        {
            focuses.Add(report.Games > 0 && report.OffensiveRebounds < OffensiveReboundsToCrash ? GamePlanFocus.CrashGlass : GamePlanFocus.PushTransition);
        }

        return new GamePlan([.. focuses.Take(GamePlan.MaxFocuses)], focuses.Contains(GamePlanFocus.StopStar) ? report.Star!.Id : null, power);
    }

    /// <summary>
    /// The post-game review of each point against the scouting report: the star's points against his average, the
    /// opponent's twos or threes against their percentages, offensive rebounds and fast-break points.
    /// </summary>
    public static IReadOnlyList<GamePlanVerdict> Review(GamePlan plan, OpponentReport report, IReadOnlyList<(PlayerId Player, string Name, BoxScore Box)> opponent, int offensiveRebounds, int fastBreakPoints)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(opponent);
        var c = CultureInfo.CurrentCulture;
        List<GamePlanVerdict> verdicts = [];
        var twoA = opponent.Sum(o => o.Box.TwoPointAttempted);
        var threeA = opponent.Sum(o => o.Box.ThreePointAttempted);
        foreach (var focus in plan.Focuses)
        {
            switch (focus)
            {
                case GamePlanFocus.StopStar:
                    var star = opponent.FirstOrDefault(o => o.Player == plan.Star);
                    var average = report.Scorers.FirstOrDefault(s => s.Id == plan.Star)?.Points;
                    var points = star.Box?.Points ?? 0;
                    var worked = average is not { } avg || points < avg;
                    verdicts.Add(new(focus, worked, string.Create(c, $"{star.Name ?? "Their star"} held to {points} points{(average is { } a ? $" (averages {a:0.0})" : string.Empty)}.")));
                    break;
                case GamePlanFocus.ProtectPaint:
                    var twoPct = twoA == 0 ? 0 : opponent.Sum(o => o.Box.TwoPointMade) / (double)twoA;
                    verdicts.Add(new(focus, report.Games == 0 || twoPct <= report.TwoPointPct, string.Create(c, $"They shot {twoPct:P0} on twos (season {report.TwoPointPct:P0}).")));
                    break;
                case GamePlanFocus.RunOffThreeLine:
                    var share = twoA + threeA == 0 ? 0 : threeA / (double)(twoA + threeA);
                    verdicts.Add(new(focus, report.Games == 0 || share <= report.ThreeShare, string.Create(c, $"{share:P0} of their shots were threes (season {report.ThreeShare:P0}).")));
                    break;
                case GamePlanFocus.CrashGlass:
                    verdicts.Add(new(focus, offensiveRebounds >= OffensiveReboundsToCrash, $"{offensiveRebounds} offensive rebounds."));
                    break;
                default:
                    verdicts.Add(new(focus, fastBreakPoints >= 12, $"{fastBreakPoints} fast-break points."));
                    break;
            }
        }

        return verdicts;
    }
}
