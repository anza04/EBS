using Ebm.Domain.Clubs;
using Ebm.Domain.Players;

namespace Ebm.Services.Inbox;

/// <summary>
/// The manager's inbox (docs/INBOX.md): what needs a decision at the user's club today — injuries and returns,
/// expiring contracts, unhappy players, the wage budget, the registration deadline and a short squad. The game-day
/// card comes from the career state, not from here.
/// </summary>
public interface IInboxService
{
    /// <summary>The club's open items on the game date, most urgent first; empty for an unknown club.</summary>
    Task<IReadOnlyList<InboxItem>> GetAsync(ClubId clubId, CancellationToken cancellationToken = default);

    /// <summary>Lets the assistant reset the club's starting five, rotation and bench around today's availability. Returns whether anything changed.</summary>
    Task<bool> AutoAdjustLineupAsync(ClubId clubId, CancellationToken cancellationToken = default);
}

public enum InboxKind
{
    MatchDay,
    Injury,
    Recovered,
    ExpiringContract,
    UnhappyPlayer,
    OverWageBudget,
    RegistrationDeadline,
    ShortOfPlayers,
    PressConference,
    BoardWarning,
    JobOffer,
    PromiseDue,

    /// <summary>The year is projected to end below the board's financial target, or in debt.</summary>
    FinancialTrouble,
}

public enum InboxPriority
{
    High,
    Normal,
    Low,
}

/// <summary>A shortcut an item offers: an action done on the spot or the screen to open.</summary>
public enum InboxAction
{
    PlayLive,
    Simulate,
    AutoLineup,
    OpenTactics,
    OpenSquad,
    OpenContracts,
    OpenMedical,
    OpenDressingRoom,
    OpenFinances,
    OpenTransferMarket,
    OpenOffice,
    OpenAcademy,
}

/// <param name="Key">Stable identity of the item, so a dismissed one stays dismissed while it does not change.</param>
public sealed record InboxItem(string Key, InboxKind Kind, InboxPriority Priority, string Title, string Text, IReadOnlyList<InboxAction> Actions)
{
    public PlayerId? PlayerId { get; init; }

    public string? PlayerName { get; init; }

    public string? FaceUrl { get; init; }
}
