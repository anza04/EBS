using Ebm.Domain.Careers;
using Ebm.Domain.Clubs;
using Ebm.Domain.Matches;
using Ebm.Domain.Office;
using Ebm.Domain.Players;

namespace Ebm.Services.Office;

/// <summary>
/// The manager's office (docs/OFFICE.md): the board's confidence and objectives, sacking and job offers, press
/// conferences and one-on-one talks with players. Works on the career's club; every method returns nothing useful
/// (<c>null</c> or empty) without a career. Rule violations throw <see cref="Domain.Common.DomainException"/>.
/// </summary>
public interface IOfficeService
{
    /// <summary>The board's view of the manager and the season's objectives, or <c>null</c> without a career.</summary>
    Task<BoardStatus?> GetBoardAsync(CancellationToken cancellationToken = default);

    /// <summary>The job offers open today, newest first.</summary>
    Task<IReadOnlyList<JobOfferLine>> GetJobOffersAsync(CancellationToken cancellationToken = default);

    /// <summary>Takes the job: the career moves to the offering club from today; the other open offers are declined.</summary>
    Task AcceptOfferAsync(JobOfferId offerId, CancellationToken cancellationToken = default);

    Task DeclineOfferAsync(JobOfferId offerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Today's press conference: before the club's game of today (while unplayed) or after it (once played), with the
    /// questions not answered yet; <c>null</c> when there is none.
    /// </summary>
    Task<PressConference?> GetPressConferenceAsync(CancellationToken cancellationToken = default);

    /// <summary>Answers one question of today's press conference and applies the effect.</summary>
    Task<PressResult> AnswerAsync(PressTopic topic, PressTone tone, CancellationToken cancellationToken = default);

    /// <summary>A club player as the one-on-one talk sees him, or <c>null</c> when he is not at the career's club.</summary>
    Task<TalkView?> GetTalkAsync(PlayerId playerId, CancellationToken cancellationToken = default);

    /// <summary>Talks to a player of the club; <paramref name="promisedMinutes"/> is required for <see cref="TalkKind.PromiseMinutes"/>.</summary>
    Task<TalkResult> TalkAsync(PlayerId playerId, TalkKind kind, int? promisedMinutes = null, CancellationToken cancellationToken = default);

    /// <summary>Open talk promises at the career's club, soonest due first.</summary>
    Task<IReadOnlyList<PromiseLine>> GetPromisesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The day's turn (called by the career after the day's games): confidence from the club's games and Monday's
    /// review, due promises, expired offers, sacking and clubs' approaches.
    /// </summary>
    Task<OfficeDay> ProcessDayAsync(DateOnly today, IReadOnlyCollection<MatchId> playedToday, CancellationToken cancellationToken = default);

    /// <summary>The board's verdict on the finished season (before the career moves on): confidence, reputation, sacking or offers.</summary>
    Task<OfficeDay> ProcessSeasonEndAsync(bool leagueObjectiveMet, bool champion, CancellationToken cancellationToken = default);
}

/// <summary>Office settings. <see cref="BoardCanSack"/> off keeps the manager in the job whatever the board thinks.</summary>
public sealed record OfficeOptions(bool BoardCanSack = true);

public sealed record BoardStatus(
    Career Career,
    Club Club,
    string Mood,
    int GamesInCharge,
    IReadOnlyList<BoardObjective> Objectives)
{
    public int Confidence => Career.BoardConfidence;

    public bool IsAtRisk => Confidence <= BoardRules.WarningConfidence;
}

/// <summary>An open job offer with the club's current league.</summary>
public sealed record JobOfferLine(JobOffer Offer, Club Club, string League);

/// <summary>Today's press conference and its unanswered questions.</summary>
public sealed record PressConference(FixtureId FixtureId, PressMoment Moment, string Title, IReadOnlyList<PressQuestion> Questions);

public sealed record PressResult(string Reaction, PressEffect Effect);

/// <summary>A player as the talk sees him: <see cref="NextTalk"/> is set while the last talk is too recent.</summary>
public sealed record TalkView(Player Player, double? RecentMinutes, int ExpectedMinutes, DateOnly? NextTalk, IReadOnlyList<int> PromiseChoices, PlayerTalk? OpenPromise)
{
    public bool CanTalk => NextTalk is null;
}

public sealed record TalkResult(TalkOutcome Outcome, int Morale);

/// <summary>An open promise of minutes.</summary>
public sealed record PromiseLine(PlayerTalk Talk, string Player, double? MinutesSince);

/// <summary>What the office did on a day (or at a season's end).</summary>
public sealed record OfficeDay(int ConfidenceChange, bool Sacked, int OffersMade, int PromisesKept, int PromisesBroken)
{
    public static OfficeDay None { get; } = new(0, false, 0, 0, 0);
}
