using System.Globalization;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Competitions;
using Ebm.Domain.Contracts;
using Ebm.Domain.Finances;
using Ebm.Domain.Management;
using Ebm.Domain.Matches;
using Ebm.Services.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Services.Finances;

/// <summary>Commercial decisions (docs/FINANCES.md §8) and the year-end outlook of the report (§4).</summary>
internal sealed partial class FinanceService
{
    /// <summary>A thin margin: the projected balance is above the target by less than this share of the expected income.</summary>
    private const double ThinMargin = 0.05;

    public async Task<CommercialView?> GetCommercialAsync(ClubId clubId, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await Repo<Club, ClubId>(s).FindAsync(clubId, cancellationToken).ConfigureAwait(false) is not { } club)
        {
            return null;
        }

        var deal = (await CommercialByClubAsync(s, cancellationToken, clubId).ConfigureAwait(false)).GetValueOrDefault(clubId)
            ?? new ClubCommercial(ClubCommercialId.New(), clubId);
        var arena = await ArenaAsync(s, club, cancellationToken).ConfigureAwait(false);
        var capacity = model.Capacity(arena?.Capacity);
        var r = club.Reputation;
        var today = clock.Today;

        CommercialOption Option(CommercialProject project, Func<int, long> value, string unit)
        {
            var level = deal.Level(project);
            var max = CommercialRules.MaxLevel(project);
            var cost = level >= max || (project == CommercialProject.ArenaExpansion && arena is null)
                ? (long?)null
                : CommercialRules.UpgradeCost(project, level + 1, r, capacity);
            return new CommercialOption(project, level, max, cost, value(level), value(Math.Min(max, level + 1)), unit);
        }

        var pricings = Enum.GetValues<TicketPricing>();
        return new CommercialView(
            club,
            capacity,
            deal.TicketPricing,
            pricings.ToDictionary(p => p, p => model.TicketPrice(r, p)),
            pricings.ToDictionary(p => p, p => model.Attendance(r, arena?.Capacity, pricing: p)),
            [
                Option(CommercialProject.Merchandise, l => CommercialRules.MerchandiseMonthly(l, r), "a month"),
                Option(CommercialProject.Hospitality, l => CommercialRules.HospitalityPerGame(l, r), "a home game"),
                Option(CommercialProject.ArenaExpansion, l => l == deal.ArenaExpansions ? capacity : capacity + CommercialRules.ExpansionSeats(capacity), "seats"),
            ],
            deal.NamingRightsUntil,
            deal.HasNamingRights(today),
            CommercialRules.NamingRightsMonthly(r));
    }

    public async Task SetTicketPricingAsync(ClubId clubId, TicketPricing pricing, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        _ = await RequireClubAsync(s, clubId, cancellationToken).ConfigureAwait(false);
        (await DealAsync(s, clubId, cancellationToken).ConfigureAwait(false)).SetTicketPricing(pricing);
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> InvestAsync(ClubId clubId, CommercialProject project, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var club = await RequireClubAsync(s, clubId, cancellationToken).ConfigureAwait(false);
        var deal = await DealAsync(s, clubId, cancellationToken).ConfigureAwait(false);
        var arena = await ArenaAsync(s, club, cancellationToken).ConfigureAwait(false);
        if (project == CommercialProject.ArenaExpansion && arena is null)
        {
            throw new DomainValidationException("The club has no home arena to expand.");
        }

        var capacity = model.Capacity(arena?.Capacity);
        var level = deal.Level(project) + 1;
        if (level > CommercialRules.MaxLevel(project))
        {
            throw new DomainValidationException("This project is already at its highest level.");
        }

        var cost = CommercialRules.UpgradeCost(project, level, club.Reputation, capacity);
        if (club.Balance < cost)
        {
            throw new DomainValidationException($"The club cannot afford it: it costs {Euros(cost)} and the balance is {Euros(club.Balance)}.");
        }

        deal.Upgrade(project);
        if (project == CommercialProject.ArenaExpansion)
        {
            arena!.UpdateDetails(arena.Name, arena.City, arena.CountryId, Math.Min(Arena.MaxCapacity, capacity + CommercialRules.ExpansionSeats(capacity)));
        }

        Ledger.Book(s, club, clock.Today, FinanceCategory.Investments, -cost, project switch
        {
            CommercialProject.Merchandise => $"Commercial department, level {level}",
            CommercialProject.Hospitality => $"Hospitality boxes, level {level}",
            _ => $"Arena expansion {level} ({arena!.Name})",
        });
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return cost;
    }

    public async Task<long> SignNamingRightsAsync(ClubId clubId, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var club = await RequireClubAsync(s, clubId, cancellationToken).ConfigureAwait(false);
        var deal = await DealAsync(s, clubId, cancellationToken).ConfigureAwait(false);
        var today = clock.Today;
        if (deal.HasNamingRights(today))
        {
            throw new DomainValidationException($"The arena's name is already sold until {deal.NamingRightsUntil:d MMM yyyy}.");
        }

        var monthly = CommercialRules.NamingRightsMonthly(club.Reputation);
        deal.SignNamingRights(today.AddYears(CommercialRules.NamingRightsYears).AddDays(-1), monthly);
        club.ChangeReputation(-CommercialRules.NamingRightsReputationCost);
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return monthly;
    }

    /// <summary>
    /// The rest of the financial year (docs/FINANCES.md §4): salaries due, the scheduled games, month-end instalments and
    /// running costs from <paramref name="today"/> to <paramref name="to"/>, the health verdict and advice.
    /// </summary>
    private async Task<FinanceOutlook> OutlookAsync(
        IServiceProvider s,
        Club club,
        ClubBudget? budget,
        DateOnly today,
        DateOnly to,
        IReadOnlyList<FinancialTransaction> ledger,
        IReadOnlyList<Contract> contracts,
        CancellationToken cancellationToken)
    {
        var deal = (await CommercialByClubAsync(s, cancellationToken, club.Id).ConfigureAwait(false)).GetValueOrDefault(club.Id);
        var pricing = deal?.TicketPricing ?? TicketPricing.Normal;
        var capacity = (await ArenaAsync(s, club, cancellationToken).ConfigureAwait(false))?.Capacity;
        long income = 0, costs = 0;

        foreach (var contract in contracts.Where(c => c.Status != ContractStatus.OnLoan))
        {
            costs += SalaryCalculator.PaymentSchedule(contract).Where(p => p.DueDate >= today && p.DueDate <= to && contract.IsRunningOn(p.DueDate)).Sum(p => p.Amount);
        }

        var fixtures = await Repo<Fixture, FixtureId>(s)
            .ListAsync(f => (f.HomeClubId == club.Id || f.AwayClubId == club.Id) && f.Date >= today && f.Date <= to, cancellationToken).ConfigureAwait(false);
        if (fixtures.Count > 0)
        {
            var competitionIds = fixtures.Select(f => f.CompetitionId).Distinct().ToList();
            var cups = (await Repo<Competition, CompetitionId>(s).ListAsync(c => competitionIds.Contains(c.Id) && c.Type != CompetitionType.League, cancellationToken).ConfigureAwait(false))
                .Select(c => c.Id).ToHashSet();
            var hosts = fixtures.Select(f => f.HomeClubId).Distinct().ToList();
            var countries = (await Repo<Club, ClubId>(s).ListAsync(c => hosts.Contains(c.Id), cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.CountryId);
            foreach (var fixture in fixtures)
            {
                var big = fixture.Stage != FixtureStage.RegularSeason || cups.Contains(fixture.CompetitionId);
                if (fixture.HomeClubId == club.Id)
                {
                    income += model.TicketSales(club.Reputation, capacity, big, pricing) + CommercialRules.HospitalityPerGame(deal?.HospitalityLevel ?? 0, club.Reputation, big);
                    costs += model.MatchdayCost(capacity);
                }
                else
                {
                    costs += model.TripCost(club.Reputation, countries.GetValueOrDefault(fixture.HomeClubId) != club.CountryId);
                }
            }
        }

        // Month ends: sponsorship and commercial instalments in; arena upkeep and the academy (as last booked) out.
        var sponsorship = budget is null ? club.WageBudget / 12 : budget.Sponsorship / 12;
        var academy = -(ledger.Where(t => t.Category == FinanceCategory.YouthAcademy).MaxBy(t => t.Date)?.Amount ?? 0);
        for (var day = today; day <= to; day = day.AddDays(1))
        {
            if (ClubFinances.IsIncomeDay(day))
            {
                income += sponsorship + CommercialRules.MerchandiseMonthly(deal?.MerchandiseLevel ?? 0, club.Reputation) + (deal?.HasNamingRights(day) == true ? deal.NamingRightsMonthly : 0);
                costs += model.MonthlyUpkeep(capacity) + academy;
            }
        }

        var months = ledger.GroupBy(t => (t.Date.Year, t.Date.Month)).OrderBy(g => g.Key)
            .Select(g => new MonthFlow(g.Key.Year, g.Key.Month, g.Where(t => t.Amount > 0).Sum(t => t.Amount), -g.Where(t => t.Amount < 0).Sum(t => t.Amount)))
            .ToList();
        var projected = club.Balance + income - costs;
        var wageBill = SalaryCommitments.Calculate(contracts.Where(c => c.PlayerId != null), today).WageBill;
        var health = Health(club.Balance, projected, budget, wageBill > club.WageBudget);

        // Cash runway: the average of the last three months; only when the club is losing money.
        var recent = months.Where(m => new DateOnly(m.Year, m.Month, 1) < new DateOnly(today.Year, today.Month, 1)).TakeLast(3).ToList();
        int? runway = recent.Count > 0 && recent.Average(m => m.Net) is < 0 and var burn
            ? Math.Max(0, (int)(club.Balance / -burn))
            : null;
        var commercial = await GetCommercialAsync(club.Id, cancellationToken).ConfigureAwait(false);
        return new FinanceOutlook(income, costs, projected, health, runway, months, Advice(club, budget, projected, wageBill, pricing, commercial));
    }

    internal static FinanceHealth Health(long balance, long projected, ClubBudget? budget, bool overWageBudget)
    {
        var target = budget?.MinimumBalance ?? 0;
        if (projected < 0 || (balance < 0 && projected < target))
        {
            return FinanceHealth.Critical;
        }

        if (projected < target || overWageBudget)
        {
            return FinanceHealth.Warning;
        }

        return budget is not null && projected - target < budget.ExpectedIncome * ThinMargin ? FinanceHealth.Stable : FinanceHealth.Healthy;
    }

    /// <summary>What the manager could do about the finances, most pressing first.</summary>
    private static List<string> Advice(Club club, ClubBudget? budget, long projected, long wageBill, TicketPricing pricing, CommercialView? commercial)
    {
        List<string> advice = [];
        if (budget is not null && projected < budget.MinimumBalance)
        {
            advice.Add($"The year is heading {Euros(budget.MinimumBalance - projected)} below the board's target: cut costs or raise income.");
        }

        if (projected < 0)
        {
            advice.Add("The club is heading into debt: sell or loan out players and avoid new signings.");
        }

        if (wageBill > club.WageBudget)
        {
            advice.Add($"The player wage bill is {Euros(wageBill - club.WageBudget)} over the wage budget: sell, loan out or release players.");
        }

        if (pricing < TicketPricing.Normal && (budget is null || projected < budget.MinimumBalance))
        {
            advice.Add("Cheap tickets cost money: normal prices would bring in more at every home game.");
        }

        if (commercial is not null)
        {
            var homeGames = Math.Max(1, budget?.HomeGames ?? 15);
            foreach (var project in commercial.Projects.Where(p => p.NextCost is { } cost && cost <= club.Balance && p.Project != CommercialProject.ArenaExpansion))
            {
                var extra = project.NextIncome - project.CurrentIncome;
                var yearly = project.Project == CommercialProject.Merchandise ? extra * 12 : extra * homeGames;
                if (yearly > 0)
                {
                    var name = project.Project == CommercialProject.Merchandise ? "commercial department" : "hospitality boxes";
                    advice.Add($"Investing {Euros(project.NextCost!.Value)} in the {name} would earn about {Euros(yearly)} a year (pays back in {Math.Ceiling(project.NextCost.Value / (double)yearly):0} years).");
                }
            }

            if (!commercial.NamingRightsActive)
            {
                advice.Add($"Selling the arena's naming rights brings {Euros(commercial.NamingRightsOffer)} a month for {CommercialRules.NamingRightsYears} years, at the cost of {CommercialRules.NamingRightsReputationCost} reputation.");
            }
        }

        if (advice.Count == 0)
        {
            advice.Add("The finances are in order.");
        }

        return advice;
    }

    private static string Euros(long amount) => $"€ {amount.ToString("N0", CultureInfo.CurrentCulture)}";

    private static async Task<Dictionary<ClubId, ClubCommercial>> CommercialByClubAsync(IServiceProvider s, CancellationToken cancellationToken, ClubId? only = null)
    {
        System.Linq.Expressions.Expression<Func<ClubCommercial, bool>>? filter = only is { } id ? c => c.ClubId == id : null;
        return (await Repo<ClubCommercial, ClubCommercialId>(s).ListAsync(filter, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.ClubId);
    }

    /// <summary>The club's commercial row, created (and added to the unit of work) when it has none yet.</summary>
    private static async Task<ClubCommercial> DealAsync(IServiceProvider s, ClubId clubId, CancellationToken cancellationToken)
    {
        if ((await CommercialByClubAsync(s, cancellationToken, clubId).ConfigureAwait(false)).GetValueOrDefault(clubId) is { } deal)
        {
            return deal;
        }

        deal = new ClubCommercial(ClubCommercialId.New(), clubId);
        Repo<ClubCommercial, ClubCommercialId>(s).Add(deal);
        return deal;
    }

    private static async Task<Club> RequireClubAsync(IServiceProvider s, ClubId clubId, CancellationToken cancellationToken) =>
        await Repo<Club, ClubId>(s).FindAsync(clubId, cancellationToken).ConfigureAwait(false)
        ?? throw new DomainValidationException("The club no longer exists in the database.");

    private static async Task<Arena?> ArenaAsync(IServiceProvider s, Club club, CancellationToken cancellationToken) =>
        club.HomeArenaId is { } id ? await Repo<Arena, ArenaId>(s).FindAsync(id, cancellationToken).ConfigureAwait(false) : null;
}
