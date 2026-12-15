using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Matches;
using Ebm.Domain.Players;

namespace Ebm.Domain.Office;

public readonly record struct JobOfferId(Guid Value) : IEntityId<JobOfferId>
{
    public static JobOfferId New() => new(Guid.CreateVersion7());

    public static JobOfferId From(Guid value) => new(value);

    public override string ToString() => Value.ToString();
}

public enum JobOfferStatus
{
    Open,
    Accepted,
    Declined,
    Expired,
}

/// <summary>A club's offer to make the manager its head coach (docs/OFFICE.md §3). Club links are plain IDs.</summary>
public sealed class JobOffer : Entity<JobOfferId>
{
    public const int ReasonMaxLength = 200;

    public JobOffer(JobOfferId id, ClubId clubId, DateOnly offeredOn, DateOnly expiresOn, string reason)
        : base(id)
    {
        ClubId = Guard.Required(clubId, nameof(clubId));
        OfferedOn = offeredOn;
        ExpiresOn = expiresOn >= offeredOn ? expiresOn : throw new DomainValidationException("A job offer cannot expire before it is made.");
        Reason = Guard.Text(reason, "Offer reason", ReasonMaxLength);
    }

    private JobOffer()
    {
    }

    public ClubId ClubId { get; private set; }

    public DateOnly OfferedOn { get; private set; }

    public DateOnly ExpiresOn { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public JobOfferStatus Status { get; private set; }

    public bool IsOpenOn(DateOnly date) => Status == JobOfferStatus.Open && date <= ExpiresOn;

    public void Close(JobOfferStatus status) => Status = status == JobOfferStatus.Open ? throw new DomainValidationException("Close an offer as accepted, declined or expired.") : status;
}

public readonly record struct PressConferenceId(Guid Value) : IEntityId<PressConferenceId>
{
    public static PressConferenceId New() => new(Guid.CreateVersion7());

    public static PressConferenceId From(Guid value) => new(value);

    public override string ToString() => Value.ToString();
}

/// <summary>An answer the manager gave in a press conference (docs/OFFICE.md §4): one row per question.</summary>
public sealed class PressAnswer : Entity<PressConferenceId>
{
    public PressAnswer(PressConferenceId id, FixtureId fixtureId, PressMoment moment, DateOnly date, PressTopic topic, PressTone tone)
        : base(id)
    {
        FixtureId = Guard.Required(fixtureId, nameof(fixtureId));
        Moment = Guard.Defined(moment, "Press moment");
        Date = date;
        Topic = Guard.Defined(topic, "Press topic");
        Tone = Guard.Defined(tone, "Press tone");
    }

    private PressAnswer()
    {
    }

    public FixtureId FixtureId { get; private set; }

    public PressMoment Moment { get; private set; }

    public DateOnly Date { get; private set; }

    public PressTopic Topic { get; private set; }

    public PressTone Tone { get; private set; }
}

public readonly record struct PlayerTalkId(Guid Value) : IEntityId<PlayerTalkId>
{
    public static PlayerTalkId New() => new(Guid.CreateVersion7());

    public static PlayerTalkId From(Guid value) => new(value);

    public override string ToString() => Value.ToString();
}

/// <summary>A one-on-one talk with a player (docs/OFFICE.md §5); a promise of minutes is reviewed on <see cref="DueOn"/>.</summary>
public sealed class PlayerTalk : Entity<PlayerTalkId>
{
    public PlayerTalk(PlayerTalkId id, PlayerId playerId, ClubId clubId, DateOnly date, TalkKind kind, int moraleChange, int? promisedMinutes = null)
        : base(id)
    {
        PlayerId = Guard.Required(playerId, nameof(playerId));
        ClubId = Guard.Required(clubId, nameof(clubId));
        Date = date;
        Kind = Guard.Defined(kind, "Talk");
        MoraleChange = moraleChange;
        if (kind == TalkKind.PromiseMinutes)
        {
            PromisedMinutes = Guard.Range(promisedMinutes ?? 0, 1, 40, "Promised minutes");
            DueOn = date.AddDays(TalkRules.PromiseDays);
            Promise = Contracts.PromiseStatus.None;
        }
    }

    private PlayerTalk()
    {
    }

    public PlayerId PlayerId { get; private set; }

    public ClubId ClubId { get; private set; }

    public DateOnly Date { get; private set; }

    public TalkKind Kind { get; private set; }

    public int MoraleChange { get; private set; }

    public int? PromisedMinutes { get; private set; }

    public DateOnly? DueOn { get; private set; }

    /// <summary><see cref="Contracts.PromiseStatus.None"/> while a promise is open; kept or broken once reviewed.</summary>
    public Contracts.PromiseStatus? Promise { get; private set; }

    public bool IsOpenPromise => Promise == Contracts.PromiseStatus.None;

    public void Review(bool kept) => Promise = IsOpenPromise ? kept ? Contracts.PromiseStatus.Kept : Contracts.PromiseStatus.Broken : throw new DomainValidationException("This promise has been reviewed already.");
}
