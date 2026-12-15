using System.Reflection;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Desktop.ViewModels.Finances;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Contracts;
using Ebm.Domain.Finances;
using Ebm.Domain.Rosters;
using Ebm.Services.Careers;
using Ebm.Services.Finances;
using Ebm.Services.Import;
using Ebm.Services.Transfers;
using Ebm.Tests.Integration.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Tests.Integration.Finances;

/// <summary>Step 23: budgets, the ledger of every income and expense, financial reports and transfer budgets.</summary>
public sealed class FinanceServiceTests : IAsyncLifetime
{
    private static readonly string SampleFolder = Path.Combine(
        typeof(FinanceServiceTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepositoryDataPath").Value!,
        "sample");

    private static readonly DateOnly Today = new(2026, 11, 9);

    private readonly TestClock _clock = new(Today);
    private TestDatabase _db = null!;

    private IFinanceService Finances => _db.Services.GetRequiredService<IFinanceService>();

    private ICareerService Careers => _db.Services.GetRequiredService<ICareerService>();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private Task<IReadOnlyList<FinancialTransaction>> LedgerAsync() => _db.ReadAsync(s => s.Repo<FinancialTransaction, FinancialTransactionId>().ListAsync());

    private Task<IReadOnlyList<Club>> ClubsAsync() => _db.ReadAsync(s => s.Repo<Club, ClubId>().ListAsync());

    [Fact]
    public async Task A_career_plans_budgets_and_books_every_income_and_expense()
    {
        _db = await TestDatabase.CreateAsync();
        var report = await _db.Services.GetRequiredService<IDataImportService>()
            .ImportAsync([Path.Combine(SampleFolder, "italy-sample.json"), Path.Combine(SampleFolder, "italy-squads.json")], new ImportOptions());
        Assert.True(report.Committed);
        var before = (await ClubsAsync()).ToDictionary(c => c.Id);
        var aurora = before.Values.Single(c => c.Name == "Aurora Milano");

        var state = await Careers.StartAsync(aurora.Id, "Test Manager");

        // Every club has a budget; the first one keeps the dataset's wage budget and funds it with sponsorship.
        var budgets = await _db.ReadAsync(s => s.Repo<ClubBudget, ClubBudgetId>().ListAsync());
        Assert.Equal(before.Count, budgets.Count);
        Assert.All(budgets, b =>
        {
            Assert.Equal(state.Season.Id, b.SeasonId);
            Assert.Equal(before[b.ClubId].WageBudget, b.WageBudget);
            Assert.True(b.ExpectedIncome >= b.ExpectedCosts);
        });
        Assert.All(budgets, b => Assert.True(b.HomeGames > 0 && b.StaffWages > 0));
        Assert.Equal(0, await Finances.PlanBudgetsAsync(state.Season.Id)); // idempotent

        // The user's commercial decisions (docs/FINANCES.md §8): paid for now, earning at home games and month ends.
        await _db.WriteAsync(s =>
        {
            var club = s.Repo<Club, ClubId>().FindAsync(aurora.Id).GetAwaiter().GetResult()!;
            club.UpdateProfile(club.City, club.Reputation, club.Balance + 5_000_000, club.WageBudget, club.BoardExpectation);
        });
        var start = (await ClubsAsync()).ToDictionary(c => c.Id, c => c.Balance);
        await Finances.SetTicketPricingAsync(aurora.Id, TicketPricing.High);
        await Finances.InvestAsync(aurora.Id, CommercialProject.Merchandise);
        await Finances.InvestAsync(aurora.Id, CommercialProject.Hospitality);

        // Play into November: matchdays and one month end.
        while ((await Careers.LoadAsync())!.Today <= new DateOnly(2026, 11, 1))
        {
            var days = await Careers.ContinueAsync(60);
            if (days.StoppedBecause == CalendarStop.UserMatch)
            {
                await Careers.PlayUserMatchAsync();
            }
        }

        // Every balance change is in the ledger.
        var ledger = await LedgerAsync();
        foreach (var club in await ClubsAsync())
        {
            Assert.Equal(club.Balance - start[club.Id], ledger.Where(t => t.ClubId == club.Id).Sum(t => t.Amount));
        }

        var categories = ledger.Select(t => t.Category).ToHashSet();
        Assert.Superset(
            new HashSet<FinanceCategory> { FinanceCategory.PlayerSalaries, FinanceCategory.StaffSalaries, FinanceCategory.Sponsorship, FinanceCategory.TicketSales, FinanceCategory.ArenaCosts, FinanceCategory.TravelCosts },
            categories);
        Assert.All(ledger.Where(t => t.Category == FinanceCategory.TicketSales), t => Assert.True(t.Amount > 0));
        Assert.All(ledger.Where(t => t.Category is FinanceCategory.TravelCosts or FinanceCategory.PlayerSalaries), t => Assert.True(t.Amount < 0));
        var own = ledger.Where(t => t.ClubId == aurora.Id).ToList();
        Assert.Equal(2, own.Count(t => t.Category == FinanceCategory.Investments && t.Amount < 0));
        Assert.Contains(own, t => t.Category == FinanceCategory.Commercial && t.Description == "Merchandise sales");
        Assert.Contains(own, t => t.Category == FinanceCategory.Commercial && t.Description!.StartsWith("Hospitality", StringComparison.Ordinal));
        Assert.DoesNotContain(ledger, t => t.ClubId != aurora.Id && t.Category is FinanceCategory.Commercial or FinanceCategory.Investments);

        // The report adds up and shows the budget, the commitments and the board's verdict.
        var finances = (await Finances.GetReportAsync(aurora.Id))!;
        Assert.Equal(state.Season.Id, finances.Season!.Id);
        Assert.NotNull(finances.Budget);
        Assert.NotNull(finances.OnTarget);
        Assert.Contains(finances.Income, l => l.Category == FinanceCategory.Sponsorship);
        Assert.Contains(finances.Expenditure, l => l.Category == FinanceCategory.PlayerSalaries);
        Assert.Equal(ledger.Where(t => t.ClubId == aurora.Id).Sum(t => t.Amount), finances.Result);
        Assert.True(finances.PlayerCommitments.WageBill > 0 && finances.StaffWageBill > 0);
        Assert.NotEmpty(finances.Recent);
        Assert.NotEmpty(await Finances.GetTransactionsAsync(aurora.Id, finances.From, finances.To));
        var outlook = finances.Outlook!;
        Assert.True(outlook.ProjectedIncome > 0 && outlook.ProjectedExpenditure > 0);
        Assert.Equal(finances.Club.Balance + outlook.ProjectedIncome - outlook.ProjectedExpenditure, outlook.ProjectedBalance);
        Assert.NotEmpty(outlook.Months);
        Assert.Equal(finances.Result, outlook.Months.Sum(m => m.Net));
        Assert.NotEmpty(outlook.Advice);

        // The finances screen shows it.
        var screen = new FinancesViewModel(Finances, new EditorLookups());
        screen.ClubId = aurora.Id;
        await screen.RefreshAsync();
        Assert.Contains("Aurora Milano", screen.Title, StringComparison.Ordinal);
        Assert.Contains(screen.Income, l => l.Label == "Sponsorship");
        Assert.NotEmpty(screen.Transactions);
        Assert.Equal(5, screen.Kpis.Count);
        Assert.NotEmpty(screen.Health);
        Assert.Equal(TicketPricing.High, screen.SelectedPricing!.Pricing);
        Assert.Contains(screen.Projects, p => p.Project == CommercialProject.Merchandise && p.Level == "Level 1/3");
        var size = Players.PlayerScreensRenderTests.RunOnSta(() =>
        {
            var resources = (System.Windows.Application.Current ?? new System.Windows.Application()).Resources;
            foreach (var name in new[] { "Shell", "Editor", "Players", "Finances" })
            {
                resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri($"pack://application:,,,/Ebm.Desktop;component/Themes/{name}.xaml") });
            }

            return Players.PlayerScreensRenderTests.Render("finances", screen);
        });
        Assert.True(size > 0, "The finances screen rendered no content.");
    }

    [Fact]
    public async Task Commercial_decisions_raise_income_at_a_price()
    {
        _db = await TestDatabase.CreateAsync(_clock);
        var world = await SampleWorld.SeedAsync(_db);
        var club = world.HomeClub.Id;
        await _db.WriteAsync(s =>
        {
            var home = s.Repo<Club, ClubId>().FindAsync(club).GetAwaiter().GetResult()!;
            home.UpdateProfile(home.City, 50, 100_000, 500_000, home.BoardExpectation);
        });
        await Finances.PlanBudgetsAsync(world.Season.Id);

        var view = (await Finances.GetCommercialAsync(club))!;
        Assert.Equal(TicketPricing.Normal, view.Pricing);
        Assert.Equal(12_000, view.Capacity);
        Assert.All(view.Projects, p => Assert.Equal(0, p.Level));
        Assert.True(view.TicketPrices[TicketPricing.High] > view.TicketPrices[TicketPricing.Normal]);
        Assert.Empty(await _db.ReadAsync(s => s.Repo<ClubCommercial, ClubCommercialId>().ListAsync())); // reading creates nothing

        // Too poor to build: nothing changes.
        await Assert.ThrowsAsync<DomainValidationException>(() => Finances.InvestAsync(club, CommercialProject.ArenaExpansion));

        await _db.WriteAsync(s =>
        {
            var home = s.Repo<Club, ClubId>().FindAsync(club).GetAwaiter().GetResult()!;
            home.UpdateProfile(home.City, 50, 20_000_000, 500_000, home.BoardExpectation);
        });
        var cost = await Finances.InvestAsync(club, CommercialProject.ArenaExpansion);
        Assert.Equal(view.Projects.Single(p => p.Project == CommercialProject.ArenaExpansion).NextCost, cost);
        Assert.Equal(13_200, (await _db.ReadAsync(s => s.Repo<Arena, ArenaId>().FindAsync(world.Arena.Id)))!.Capacity);
        Assert.Equal(20_000_000 - cost, (await ClubsAsync()).Single(c => c.Id == club).Balance);
        Assert.Contains(await LedgerAsync(), t => (t.ClubId, t.Category, t.Amount) == (club, FinanceCategory.Investments, -cost));

        await Finances.SetTicketPricingAsync(club, TicketPricing.VeryHigh);
        var monthly = await Finances.SignNamingRightsAsync(club);
        Assert.Equal(CommercialRules.NamingRightsMonthly(50), monthly);
        Assert.Equal(50 - CommercialRules.NamingRightsReputationCost, (await ClubsAsync()).Single(c => c.Id == club).Reputation);
        await Assert.ThrowsAsync<DomainValidationException>(() => Finances.SignNamingRightsAsync(club));

        view = (await Finances.GetCommercialAsync(club))!;
        Assert.Equal(TicketPricing.VeryHigh, view.Pricing);
        Assert.True(view.NamingRightsActive);
        Assert.Equal(1, view.Projects.Single(p => p.Project == CommercialProject.ArenaExpansion).Level);

        // The outlook counts the naming rights at every remaining month end and suggests what is still affordable.
        var report = (await Finances.GetReportAsync(club))!;
        Assert.True(report.Outlook!.ProjectedIncome >= monthly);
        Assert.Contains(report.Outlook.Advice, a => a.Contains("commercial department", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Transfers_and_bonuses_are_booked_and_use_up_the_transfer_budget()
    {
        _db = await TestDatabase.CreateAsync(_clock);
        var world = await SampleWorld.SeedAsync(_db);
        await _db.WriteAsync(s =>
        {
            var away = s.Repo<Club, ClubId>().FindAsync(world.AwayClub.Id).GetAwaiter().GetResult()!;
            away.UpdateProfile(away.City, 50, 4_000_000, 500_000, away.BoardExpectation);
        });
        Assert.Equal(2, await Finances.PlanBudgetsAsync(world.Season.Id));
        var budget = (await Finances.GetReportAsync(world.AwayClub.Id))!.Budget!;
        Assert.Equal(2_000_000, budget.TransferBudget);

        var market = _db.Services.GetRequiredService<ITransferService>();
        var listing = (await market.GetMarketPlayerAsync(world.Player.Id, world.AwayClub.Id))!;
        var terms = new ContractTerms(Today, Today.AddYears(2).AddDays(-1), listing.AskingSalary, SigningBonus: 25_000);
        await market.BuyAsync(world.Player.Id, world.AwayClub.Id, listing.Valuation.AskingFee, terms, RosterRole.Inactive);

        var fee = listing.Valuation.AskingFee;
        var ledger = await LedgerAsync();
        Assert.Contains(ledger, t => (t.ClubId, t.Category, t.Amount) == (world.HomeClub.Id, FinanceCategory.TransferFees, fee));
        Assert.Contains(ledger, t => (t.ClubId, t.Category, t.Amount) == (world.AwayClub.Id, FinanceCategory.TransferFees, -fee));
        Assert.Contains(ledger, t => (t.ClubId, t.Category, t.Amount) == (world.AwayClub.Id, FinanceCategory.SigningBonuses, -25_000L));
        var report = (await Finances.GetReportAsync(world.AwayClub.Id))!;
        Assert.Equal(2_000_000 - fee - 25_000, report.TransferBudgetLeft);
        Assert.Equal(-(fee + 25_000), report.Result);
        Assert.Equal(4_000_000 - fee - 25_000, report.Club.Balance);

        // The seller's sale adds to its transfer budget.
        var seller = (await Finances.GetReportAsync(world.HomeClub.Id))!;
        Assert.Equal(seller.Budget!.TransferBudget + fee, seller.TransferBudgetLeft);
    }
}
