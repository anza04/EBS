using System.Globalization;
using Ebm.Domain.Chemistry;
using Ebm.Domain.Clubs;
using Ebm.Domain.Medical;
using Ebm.Domain.Players;
using Ebm.Services.Chemistry;
using Ebm.Services.Contracts;
using Ebm.Services.Finances;
using Ebm.Services.Management;
using Ebm.Services.Medical;
using Ebm.Services.Office;
using Ebm.Services.Transfers;

namespace Ebm.Services.Inbox;

/// <summary>Implements <see cref="IInboxService"/> over the medical, contract, chemistry and transfer services.</summary>
internal sealed class InboxService(
    IMedicalService medical,
    IContractService contracts,
    IChemistryService chemistry,
    ITransferService transfers,
    IClubManagementService management,
    GameClock clock,
    IOfficeService? office = null,
    IFinanceService? finances = null) : IInboxService
{
    /// <summary>Days an injury or a return stays in the inbox.</summary>
    public const int RecentDays = 7;

    /// <summary>Contracts ending within this many days are flagged; within <see cref="UrgentContractDays"/> they are urgent.</summary>
    public const int ContractDays = 120;

    public const int UrgentContractDays = 30;

    /// <summary>Days before a registration deadline the inbox warns.</summary>
    public const int DeadlineDays = 7;

    /// <summary>Fewer fit players than this is a short squad.</summary>
    public const int MinimumFit = 8;

    public async Task<IReadOnlyList<InboxItem>> GetAsync(ClubId clubId, CancellationToken cancellationToken = default)
    {
        var today = clock.Today;
        List<InboxItem> items = [];
        if (await medical.GetClubMedicalAsync(clubId, cancellationToken).ConfigureAwait(false) is { } room)
        {
            Medical(room, today, items);
        }

        if (await contracts.GetClubContractsAsync(clubId, cancellationToken).ConfigureAwait(false) is { } book)
        {
            Contracts(book, today, items);
        }

        if (await chemistry.GetClubChemistryAsync(clubId, cancellationToken).ConfigureAwait(false) is { } dressingRoom)
        {
            items.AddRange(dressingRoom.Members.Where(m => m.Satisfaction == RoleSatisfaction.Unhappy).Select(m => new InboxItem(
                $"unhappy:{m.Place.Player.Id}",
                InboxKind.UnhappyPlayer,
                m.InConflict ? InboxPriority.Normal : InboxPriority.Low,
                $"{m.Place.Player.FullName} is unhappy",
                $"He expects about {m.Place.ExpectedMinutes} minutes a game{(m.RecentMinutes is { } played ? $" and has been playing {played:0}" : string.Empty)}{(m.InConflict ? "; he has fallen out with a teammate" : string.Empty)}.",
                [InboxAction.OpenDressingRoom, InboxAction.OpenTactics])
            {
                PlayerId = m.Place.Player.Id,
                PlayerName = m.Place.Player.FullName,
                FaceUrl = m.Place.Player.FaceUrl,
            }));
        }

        if (finances is not null && await finances.GetReportAsync(clubId, cancellationToken).ConfigureAwait(false) is { Outlook: { Health: FinanceHealth.Warning or FinanceHealth.Critical } outlook } report
            && (outlook.ProjectedBalance < 0 || (report.Budget is { } budget && outlook.ProjectedBalance < budget.MinimumBalance)))
        {
            items.Add(new InboxItem(
                $"finances:{report.From:yyyy}:{outlook.Health}",
                InboxKind.FinancialTrouble,
                outlook.Health == FinanceHealth.Critical ? InboxPriority.High : InboxPriority.Normal,
                outlook.ProjectedBalance < 0 ? "Heading into debt" : "Finances below the board's target",
                $"The balance is projected to end the year at {outlook.ProjectedBalance.ToString("N0", CultureInfo.InvariantCulture)}. {outlook.Advice[0]}",
                [InboxAction.OpenFinances, InboxAction.OpenTransferMarket]));
        }

        var window = await transfers.GetRegistrationWindowAsync(clubId, cancellationToken).ConfigureAwait(false);
        if (window is { IsOpen: true, Deadline: { } deadline } && deadline.DayNumber - today.DayNumber is >= 0 and <= DeadlineDays and var days)
        {
            items.Add(new InboxItem(
                $"deadline:{deadline:yyyy-MM-dd}",
                InboxKind.RegistrationDeadline,
                days <= 2 ? InboxPriority.Normal : InboxPriority.Low,
                "Registration deadline",
                $"New players can be registered for {window.Competition} until {Day(deadline)} ({Days(days)}).",
                [InboxAction.OpenTransferMarket]));
        }

        if (office is not null)
        {
            await OfficeAsync(office, today, items, cancellationToken).ConfigureAwait(false);
        }

        return [.. items.OrderBy(i => i.Priority).ThenBy(i => i.Kind)];
    }

    /// <summary>The office (docs/OFFICE.md): the sack or the board's warning, job offers, the press conference, promises falling due.</summary>
    private static async Task OfficeAsync(IOfficeService office, DateOnly today, List<InboxItem> items, CancellationToken cancellationToken)
    {
        if (await office.GetBoardAsync(cancellationToken).ConfigureAwait(false) is { } board)
        {
            if (board.Career.IsSacked)
            {
                items.Add(new InboxItem("sacked", InboxKind.BoardWarning, InboxPriority.High, "You have been sacked", "The board has lost faith in you. Choose one of your job offers to carry on.", [InboxAction.OpenOffice]));
            }
            else if (board.IsAtRisk)
            {
                items.Add(new InboxItem($"board:{board.Confidence / 5}", InboxKind.BoardWarning, InboxPriority.High, "The board is losing patience", $"Board confidence is down to {board.Confidence}/100. Results are needed, and soon.", [InboxAction.OpenOffice]));
            }
        }

        var offers = await office.GetJobOffersAsync(cancellationToken).ConfigureAwait(false);
        if (offers.Count > 0)
        {
            items.Add(new InboxItem(
                $"offers:{string.Join(',', offers.Select(o => o.Offer.Id))}",
                InboxKind.JobOffer,
                InboxPriority.Normal,
                offers.Count == 1 ? $"Job offer from {offers[0].Club.Name}" : $"{offers.Count} job offers",
                string.Join(" ", offers.Select(o => o.Offer.Reason)),
                [InboxAction.OpenOffice]));
        }

        if (await office.GetPressConferenceAsync(cancellationToken).ConfigureAwait(false) is { } press)
        {
            items.Add(new InboxItem(
                $"press:{press.FixtureId}:{press.Moment}:{press.Questions.Count}",
                InboxKind.PressConference,
                InboxPriority.Normal,
                press.Moment == Domain.Office.PressMoment.PreMatch ? "The press is waiting before the game" : "Post-game press conference",
                $"{press.Questions.Count} question{(press.Questions.Count == 1 ? string.Empty : "s")}: \"{press.Questions[0].Question}\"",
                [InboxAction.OpenOffice]));
        }

        foreach (var promise in (await office.GetPromisesAsync(cancellationToken).ConfigureAwait(false)).Where(p => p.Talk.DueOn is { } due && due.DayNumber - today.DayNumber <= DeadlineDays))
        {
            var played = promise.MinutesSince is { } m ? $"he is playing {m:0.0}" : "he has not played yet";
            items.Add(new InboxItem(
                $"promise:{promise.Talk.Id}",
                InboxKind.PromiseDue,
                InboxPriority.Low,
                $"Promise to {promise.Player} falls due",
                $"You promised him {promise.Talk.PromisedMinutes} minutes a game until {Day(promise.Talk.DueOn!.Value)}; {played}.",
                [InboxAction.OpenTactics, InboxAction.OpenDressingRoom])
            {
                PlayerId = promise.Talk.PlayerId,
                PlayerName = promise.Player,
            });
        }
    }

    public async Task<bool> AutoAdjustLineupAsync(ClubId clubId, CancellationToken cancellationToken = default) =>
        await management.PrepareMatchdayAsync([clubId], cancellationToken).ConfigureAwait(false) > 0;

    private static void Medical(ClubMedical room, DateOnly today, List<InboxItem> items)
    {
        foreach (var p in room.Players.Where(p => p.Injury is { } i && today.DayNumber - i.OccurredOn.DayNumber <= RecentDays))
        {
            var injury = p.Injury!;
            var out_ = Math.Max(0, injury.EstimatedReturn.DayNumber - today.DayNumber);
            items.Add(new InboxItem(
                $"injury:{injury.Id}",
                InboxKind.Injury,
                InboxPriority.High,
                $"{p.Player.FullName} injured",
                $"{InjuryCatalog.Of(injury.Type).Name} ({PlayerCatalog.DisplayName(injury.Severity).ToLowerInvariant()}), out for about {Days(out_)}, expected back {Day(injury.EstimatedReturn)}. Change the rotation?",
                [InboxAction.AutoLineup, InboxAction.OpenTactics, InboxAction.OpenMedical])
            {
                PlayerId = p.Player.Id,
                PlayerName = p.Player.FullName,
                FaceUrl = p.Player.FaceUrl,
            });
        }

        var injured = room.Players.Where(p => p.Injury is not null).Select(p => p.Player.Id).ToHashSet();
        foreach (var record in room.History.Where(h => h.Injury.RecoveredOn is { } back && today.DayNumber - back.DayNumber is >= 0 and <= RecentDays && !injured.Contains(h.Injury.PlayerId)))
        {
            var player = room.Players.FirstOrDefault(p => p.Player.Id == record.Injury.PlayerId)?.Player;
            if (player is null)
            {
                continue;
            }

            items.Add(new InboxItem(
                $"back:{record.Injury.Id}",
                InboxKind.Recovered,
                InboxPriority.Normal,
                $"{player.FullName} is fit again",
                $"Back from {InjuryCatalog.Of(record.Injury.Type).Name.ToLowerInvariant()} since {Day(record.Injury.RecoveredOn!.Value)}. Put him back in the rotation?",
                [InboxAction.AutoLineup, InboxAction.OpenTactics])
            {
                PlayerId = player.Id,
                PlayerName = player.FullName,
                FaceUrl = player.FaceUrl,
            });
        }

        var fit = room.Players.Count - injured.Count;
        if (fit < MinimumFit)
        {
            items.Add(new InboxItem(
                $"short:{fit}",
                InboxKind.ShortOfPlayers,
                InboxPriority.High,
                "Short of players",
                $"Only {fit} fit player{(fit == 1 ? string.Empty : "s")} in the squad. Sign cover or promote a youngster.",
                [InboxAction.OpenTransferMarket, InboxAction.OpenSquad]));
        }
    }

    private static void Contracts(ClubContracts book, DateOnly today, List<InboxItem> items)
    {
        var upcoming = book.Current.Where(l => l.IsUpcoming && l.Contract.PlayerId is not null).Select(l => l.Contract.PlayerId!.Value).ToHashSet();
        foreach (var line in book.Current.Where(l => l.IsRunning && l.Contract.PlayerId is { } id && !upcoming.Contains(id)))
        {
            var end = line.Contract.EffectiveEndDate;
            var days = end.DayNumber - today.DayNumber;
            if (days is < 0 or > ContractDays)
            {
                continue;
            }

            var option = line.Contract.ClubOptionUntil is { } until && until >= today ? $" You hold a club option until {Day(until)}." : string.Empty;
            items.Add(new InboxItem(
                $"contract:{line.Contract.Id}",
                InboxKind.ExpiringContract,
                days <= UrgentContractDays ? InboxPriority.Normal : InboxPriority.Low,
                $"{line.Player}'s contract is expiring",
                $"It ends on {Day(end)} ({Days(days)} left).{option} Renew him or let him go?",
                [InboxAction.OpenContracts])
            {
                PlayerId = line.Contract.PlayerId,
                PlayerName = line.Player,
                FaceUrl = line.FaceUrl,
            });
        }

        if (book.WageBudgetLeft < 0)
        {
            items.Add(new InboxItem(
                "wages",
                InboxKind.OverWageBudget,
                InboxPriority.Normal,
                "Over the wage budget",
                $"The wage bill is {(-book.WageBudgetLeft).ToString("N0", CultureInfo.InvariantCulture)} over budget. The board will not like it.",
                [InboxAction.OpenFinances, InboxAction.OpenContracts]));
        }
    }

    private static string Day(DateOnly date) => date.ToString("d MMM", CultureInfo.InvariantCulture);

    private static string Days(int days) => days == 1 ? "1 day" : $"{days} days";
}
