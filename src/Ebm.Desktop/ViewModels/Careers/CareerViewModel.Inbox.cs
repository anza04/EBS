using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Desktop.ViewModels.Players;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Services.Inbox;
using Ebm.Services.Matches;

namespace Ebm.Desktop.ViewModels.Careers;

/// <summary>A button of an inbox card.</summary>
public sealed record InboxButton(InboxCard Card, InboxAction Action, string Label, bool IsPrimary);

/// <summary>An inbox item on the home screen with its shortcut buttons.</summary>
public sealed class InboxCard
{
    public InboxCard(InboxItem item)
    {
        Item = item;
        Buttons = [.. item.Actions.Select((a, i) => new InboxButton(this, a, Label(a), i == 0))];
    }

    public InboxItem Item { get; }

    public IReadOnlyList<InboxButton> Buttons { get; }

    public string Title => Item.Title;

    public string Text => Item.Text;

    public bool IsHigh => Item.Priority == InboxPriority.High;

    public bool IsMatch => Item.Kind == InboxKind.MatchDay;

    public bool HasFace => Item.PlayerId is not null;

    public string? FaceUrl => Item.FaceUrl;

    public string FaceInitials => PlayerFaceText.Initials(Item.PlayerName ?? string.Empty);

    /// <summary>A Segoe MDL2 glyph for the kind.</summary>
    public string Icon => Item.Kind switch
    {
        InboxKind.MatchDay => "",
        InboxKind.Injury => "",
        InboxKind.Recovered => "",
        InboxKind.ExpiringContract => "",
        InboxKind.UnhappyPlayer => "",
        InboxKind.OverWageBudget or InboxKind.FinancialTrouble => "",
        InboxKind.RegistrationDeadline => "",
        InboxKind.PressConference => "",
        InboxKind.BoardWarning => "",
        InboxKind.JobOffer => "",
        InboxKind.PromiseDue => "",
        _ => "",
    };

    private static string Label(InboxAction action) => action switch
    {
        InboxAction.PlayLive => "▶ Play live",
        InboxAction.Simulate => "Simulate",
        InboxAction.AutoLineup => "Let the assistant fix the rotation",
        InboxAction.OpenTactics => "Change rotation",
        InboxAction.OpenSquad => "Squad",
        InboxAction.OpenContracts => "Contracts",
        InboxAction.OpenMedical => "Medical room",
        InboxAction.OpenDressingRoom => "Dressing room",
        InboxAction.OpenFinances => "Finances",
        InboxAction.OpenOffice => "Office",
        InboxAction.OpenAcademy => "Youth academy",
        _ => "Transfer market",
    };
}

/// <summary>
/// The home-screen inbox (docs/INBOX.md): shortcuts to the decisions waiting at the user's club — today's game
/// (play live or simulate), injuries and returns, expiring contracts and more. Dismissed items stay hidden for the
/// session while they do not change.
/// </summary>
public sealed partial class CareerViewModel
{
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInbox), nameof(InboxEmpty), nameof(InboxHeader))]
    private IReadOnlyList<InboxCard> _inboxCards = [];

    public IInboxService? Inbox { get; init; }

    public Action<Screen>? Navigate { get; init; }

    /// <summary>Opens the fixture in the match centre with the club's side managed.</summary>
    public Func<FixtureLine, ClubId, Task>? PlayLive { get; init; }

    public bool HasInbox => InboxCards.Count > 0;

    public bool InboxEmpty => InboxCards.Count == 0 && State is not null;

    public string InboxHeader => InboxCards.Count == 0 ? "Inbox" : $"Inbox · {InboxCards.Count}";

    private ClubId? InboxClub => State?.Club.Id;

    private async Task LoadInboxAsync()
    {
        if (InboxClub is not { } club)
        {
            InboxCards = [];
            return;
        }

        List<InboxItem> items = [];
        if (State is { MatchToday: true, NextFixture: { } next })
        {
            var where = next.Fixture.HomeClubId == club ? "at home" : "away";
            items.Add(new InboxItem(
                $"match:{next.Fixture.Id}",
                InboxKind.MatchDay,
                InboxPriority.High,
                $"Game day: {next.HomeClub} – {next.AwayClub}",
                $"You play {where} today. Coach it live from the bench or let it simulate.",
                [InboxAction.PlayLive, InboxAction.Simulate, InboxAction.OpenTactics]));
        }

        if (Inbox is not null)
        {
            items.AddRange(await Inbox.GetAsync(club));
        }

        InboxCards = [.. items.Where(i => !_dismissed.Contains(i.Key)).Select(i => new InboxCard(i))];
    }

    [RelayCommand]
    private void DismissInbox(InboxCard? card)
    {
        if (card is null)
        {
            return;
        }

        _dismissed.Add(card.Item.Key);
        InboxCards = [.. InboxCards.Where(c => c != card)];
    }

    [RelayCommand]
    private Task InboxActionAsync(InboxButton? button) => RunAsync(async () =>
    {
        if (button is null)
        {
            return null;
        }

        switch (button.Action)
        {
            case InboxAction.PlayLive:
                var next = State?.NextFixture ?? throw new DomainValidationException("There is no match to play.");
                if (PlayLive is null)
                {
                    throw new DomainValidationException("The match centre is not available.");
                }

                await PlayLive(next, State.Club.Id);
                return null;
            case InboxAction.Simulate:
                await PlayMatchAsync();
                return Message;
            case InboxAction.AutoLineup:
                var club = InboxClub ?? throw new DomainValidationException("Start a career first.");
                var changed = Inbox is not null && await Inbox.AutoAdjustLineupAsync(club);
                _dismissed.Add(button.Card.Item.Key);
                await _reloadAll();
                return changed ? "The assistant reset the starting five, rotation and bench." : "The rotation already fits: nothing to change.";
            default:
                Navigate?.Invoke(button.Action switch
                {
                    InboxAction.OpenTactics => Screen.Tactics,
                    InboxAction.OpenSquad => Screen.Squad,
                    InboxAction.OpenContracts => Screen.ClubContracts,
                    InboxAction.OpenMedical => Screen.Medical,
                    InboxAction.OpenDressingRoom => Screen.DressingRoom,
                    InboxAction.OpenFinances => Screen.Finances,
                    InboxAction.OpenOffice => Screen.Office,
                    InboxAction.OpenAcademy => Screen.YouthAcademy,
                    _ => Screen.TransferMarket,
                });
                return null;
        }
    });
}
