using Ebm.Domain.Clubs;

namespace Ebm.Domain.Office;

/// <summary>The board's three objectives for a season (docs/OFFICE.md §1).</summary>
public enum BoardObjectiveKind
{
    /// <summary>The league finish: the club's <see cref="BoardExpectation"/>.</summary>
    League,

    /// <summary>Keep the wage bill within the wage budget and the bank balance out of the red.</summary>
    Finances,

    /// <summary>Give young players (21 or under) first-team minutes.</summary>
    Youth,
}

/// <summary>How an objective is going.</summary>
public enum ObjectiveProgress
{
    OnTrack,
    Behind,
    Met,
    Missed,
}

/// <summary>One board objective and how it is going.</summary>
public sealed record BoardObjective(BoardObjectiveKind Kind, string Title, string Detail, ObjectiveProgress Progress);

/// <summary>A club that could offer the manager a job.</summary>
public sealed record JobCandidate(ClubId ClubId, int Reputation);

/// <summary>
/// Board confidence, sacking, the manager's reputation and job offers (docs/OFFICE.md §1–3). Pure; constants are the
/// tuning knobs the document lists.
/// </summary>
public static class BoardRules
{
    public const int StartConfidence = 60;

    public const int StartReputation = 40;

    /// <summary>At or below this confidence (after <see cref="GraceGames"/> games in charge) the manager is sacked.</summary>
    public const int SackThreshold = 10;

    /// <summary>At or below this confidence the board warns the manager.</summary>
    public const int WarningConfidence = 30;

    /// <summary>Games in charge before the board can sack the manager.</summary>
    public const int GraceGames = 6;

    /// <summary>A game against a club this many reputation points apart is an upset either way.</summary>
    public const int UpsetGap = 10;

    /// <summary>League games played before the table counts in the weekly review.</summary>
    public const int TableGames = 5;

    /// <summary>First-team minutes of players 21 or under the youth objective asks for.</summary>
    public const int YouthMinutesTarget = 400;

    public const int YoungAge = 21;

    /// <summary>Days a job offer stays open.</summary>
    public const int OfferDays = 14;

    /// <summary>Chance, on the first of each month, that a bigger club approaches a manager the board is happy with.</summary>
    public const double MonthlyApproachChance = 0.12;

    /// <summary>Confidence change after one of the club's games.</summary>
    public static int GameChange(bool won, int margin, int ownReputation, int opponentReputation, bool bigGame)
    {
        var gap = opponentReputation - ownReputation;
        var change = won
            ? gap >= UpsetGap ? 3 : 1
            : gap <= -UpsetGap ? -2 : gap >= UpsetGap ? 0 : -1;
        change += !won && margin <= -20 ? -1 : 0;
        return bigGame ? change * 3 / 2 : change;
    }

    /// <summary>
    /// The worst league position that still meets the expectation, for the weekly review: champions 1, promotion the
    /// promotion places (at least 1), playoffs the cut (else a quarter of the table), mid-table two thirds, survival the
    /// places above the relegation zone.
    /// </summary>
    public static int TargetPosition(BoardExpectation expectation, int clubs, int playoffCut, int promotionPlaces, int relegationPlaces) => expectation switch
    {
        BoardExpectation.WinTitle => 1,
        BoardExpectation.WinPromotion => Math.Max(1, promotionPlaces),
        BoardExpectation.ReachPlayoffs => playoffCut > 0 ? playoffCut : Math.Max(1, clubs / 4),
        BoardExpectation.MidTable => ((clubs * 2) + 2) / 3,
        _ => Math.Max(1, clubs - Math.Max(1, relegationPlaces)),
    };

    /// <summary>Monday's review: the table against the target (once <see cref="TableGames"/> are played) and the money.</summary>
    public static int WeekChange(int? position, int target, int gamesPlayed, bool overWageBudget, bool inDebt)
    {
        var change = 0;
        if (position is { } p && gamesPlayed >= TableGames)
        {
            change += (p - target) switch
            {
                <= 0 => 1,
                <= 2 => 0,
                <= 5 => -1,
                _ => -2,
            };
        }

        return change - (overWageBudget ? 1 : 0) - (inDebt ? 1 : 0);
    }

    /// <summary>The season's verdict on confidence: the league objective weighs most.</summary>
    public static int SeasonChange(bool leagueMet, bool champion, bool financesMet, bool youthMet) =>
        (leagueMet ? 12 : -20) + (champion ? 8 : 0) + (financesMet ? 4 : -6) + (youthMet ? 3 : -3);

    /// <summary>A new season starts halfway between the old confidence and <see cref="StartConfidence"/>, never below 35.</summary>
    public static int NewSeasonConfidence(int confidence) => Math.Max(35, (confidence + StartConfidence) / 2);

    /// <summary>The manager's reputation change from a season.</summary>
    public static int ReputationChange(bool leagueMet, bool champion, int clubReputation, int managerReputation) =>
        (leagueMet ? 3 : -4) + (champion ? 6 : 0) + (leagueMet && clubReputation > managerReputation ? 2 : 0);

    public static bool ShouldSack(int confidence, int gamesInCharge) => confidence <= SackThreshold && gamesInCharge >= GraceGames;

    /// <summary>
    /// The clubs that offer a job. Sacked: up to three clubs a little below the manager's level (reputation 25 to 3
    /// below his). Otherwise up to <paramref name="max"/> clubs bigger than his own and within his reach (at most
    /// 8 above his reputation). Picked at random among the candidates.
    /// </summary>
    public static IReadOnlyList<ClubId> Offers(IReadOnlyList<JobCandidate> candidates, int managerReputation, int currentClubReputation, bool sacked, int max, Random random)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(random);
        var pool = sacked
            ? candidates.Where(c => c.Reputation <= managerReputation - 3 && c.Reputation >= managerReputation - 25).ToList()
            : candidates.Where(c => c.Reputation > currentClubReputation && c.Reputation <= managerReputation + 8).ToList();
        if (sacked && pool.Count < 2)
        {
            // Nobody at his level: the lowest clubs always need a coach.
            pool = [.. candidates.OrderBy(c => c.Reputation).Take(6)];
        }

        return [.. pool.OrderBy(c => c.ClubId.Value).OrderBy(_ => random.Next()).Take(sacked ? 3 : max).Select(c => c.ClubId)];
    }

    /// <summary>The confidence a manager can read at a glance.</summary>
    public static string Mood(int confidence) => confidence switch
    {
        >= 80 => "Delighted",
        >= 60 => "Satisfied",
        >= 45 => "Patient",
        > WarningConfidence => "Concerned",
        > SackThreshold + 5 => "Losing patience",
        _ => "Your job is at risk",
    };
}
