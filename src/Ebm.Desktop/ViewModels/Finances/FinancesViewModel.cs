using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Desktop.ViewModels.Contracts;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Desktop.ViewModels.Players;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Finances;
using Ebm.Services.Finances;

namespace Ebm.Desktop.ViewModels.Finances;

/// <summary>One booking in the club's ledger.</summary>
public sealed class TransactionRowViewModel(FinancialTransaction transaction)
{
    public string Date => Money.Date(transaction.Date);

    public string Category => FinancesViewModel.Name(transaction.Category);

    public string Description => transaction.Description ?? string.Empty;

    public string Amount => Money.Euros(transaction.Amount);
}

/// <summary>A key figure at the top of the screen; <see cref="Tone"/> is Good, Bad or empty (neutral).</summary>
public sealed record KpiTile(string Label, string Value, string Note, string Tone = "");

/// <summary>One month of the cash-flow chart: bar lengths in pixels, scaled to the biggest month.</summary>
public sealed record MonthRow(string Month, string Income, string Expenditure, string Net, double IncomeBar, double ExpenditureBar, bool Positive)
{
    public const double MaxBar = 160;
}

/// <summary>A ticket pricing to pick, with this club's price and attendance.</summary>
public sealed record PricingOption(TicketPricing Pricing, string Text);

/// <summary>A commercial project with its next step.</summary>
public sealed record ProjectRow(CommercialProject Project, string Name, string Level, string Effect, string Cost, bool CanBuild);

/// <summary>
/// The club's finances (docs/FINANCES.md): a health verdict and key figures at a glance, the year-end projection and
/// advice, monthly cash flow, the board's budget, income and expenditure by category, salary commitments, the ledger,
/// and the commercial decisions that raise income (ticket pricing, merchandise, hospitality, arena, naming rights).
/// </summary>
public sealed partial class FinancesViewModel : ObservableObject
{
    private readonly IFinanceService _finances;
    private readonly Func<Task>? _reloadAll;
    private bool _loading;

    [ObservableProperty]
    private ClubId? _clubId;

    [ObservableProperty]
    private string _title = "Choose a club";

    [ObservableProperty]
    private string _health = string.Empty;

    /// <summary>Healthy, Stable, Warning or Critical (drives the banner colour).</summary>
    [ObservableProperty]
    private string _healthLevel = string.Empty;

    [ObservableProperty]
    private string _healthText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<KpiTile> _kpis = [];

    [ObservableProperty]
    private IReadOnlyList<string> _advice = [];

    [ObservableProperty]
    private IReadOnlyList<MonthRow> _months = [];

    [ObservableProperty]
    private IReadOnlyList<InfoLine> _summary = [];

    [ObservableProperty]
    private IReadOnlyList<InfoLine> _budget = [];

    [ObservableProperty]
    private IReadOnlyList<InfoLine> _income = [];

    [ObservableProperty]
    private IReadOnlyList<InfoLine> _expenditure = [];

    [ObservableProperty]
    private IReadOnlyList<InfoLine> _commitments = [];

    [ObservableProperty]
    private IReadOnlyList<TransactionRowViewModel> _transactions = [];

    [ObservableProperty]
    private IReadOnlyList<PricingOption> _pricingOptions = [];

    [ObservableProperty]
    private PricingOption? _selectedPricing;

    [ObservableProperty]
    private IReadOnlyList<ProjectRow> _projects = [];

    [ObservableProperty]
    private string _namingRights = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignNamingRightsCommand))]
    private bool _canSignNamingRights;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _isError;

    public FinancesViewModel(IFinanceService finances, EditorLookups lookups, Func<Task>? reloadAll = null)
    {
        ArgumentNullException.ThrowIfNull(finances);
        _finances = finances;
        _reloadAll = reloadAll;
        Lookups = lookups;
    }

    public EditorLookups Lookups { get; }

    internal static string Name(FinanceCategory category) => category switch
    {
        FinanceCategory.PlayerSalaries => "Player salaries",
        FinanceCategory.StaffSalaries => "Staff salaries",
        FinanceCategory.SigningBonuses => "Signing bonuses",
        FinanceCategory.Settlements => "Contract settlements",
        FinanceCategory.TransferFees => "Transfer fees",
        FinanceCategory.LoanFees => "Loans",
        FinanceCategory.TicketSales => "Ticket sales",
        FinanceCategory.PrizeMoney => "Prize money",
        FinanceCategory.ArenaCosts => "Arena",
        FinanceCategory.TravelCosts => "Travel",
        FinanceCategory.YouthAcademy => "Youth academy",
        FinanceCategory.Commercial => "Commercial",
        FinanceCategory.Investments => "Investments",
        _ => category.ToString(),
    };

    internal static string Name(TicketPricing pricing) => pricing switch
    {
        TicketPricing.VeryLow => "Very low",
        TicketPricing.VeryHigh => "Very high",
        _ => pricing.ToString(),
    };

    internal static string Name(CommercialProject project) => project switch
    {
        CommercialProject.Merchandise => "Commercial department",
        CommercialProject.Hospitality => "Hospitality boxes",
        _ => "Arena expansion",
    };

    public async Task RefreshAsync()
    {
        var data = ClubId is { } id ? await _finances.GetReportAsync(id) : null;
        var commercial = ClubId is { } club ? await _finances.GetCommercialAsync(club) : null;
        if (data is null)
        {
            Title = "Choose a club";
            Health = HealthLevel = HealthText = NamingRights = string.Empty;
            Kpis = [];
            Advice = [];
            Months = [];
            Summary = Budget = Income = Expenditure = Commitments = [];
            Transactions = [];
            PricingOptions = [];
            Projects = [];
            CanSignNamingRights = false;
            return;
        }

        Title = $"{data.Club.Name} · finances {Money.Date(data.From)} – {Money.Date(data.To)}";
        Overview(data);
        Summary =
        [
            new("Balance", Money.Euros(data.Club.Balance)),
            new("Income this year", Money.Euros(data.TotalIncome)),
            new("Expenditure this year", Money.Euros(data.TotalExpenditure)),
            new(data.Result >= 0 ? "Profit" : "Loss", Money.Euros(Math.Abs(data.Result))),
            new("Board's target", data.Budget is { } target
                ? $"balance of at least {Money.Euros(target.MinimumBalance)} at year end · {(data.OnTarget == true ? "on target" : "below target")}"
                : "no budget set"),
        ];
        Budget = data.Budget is not { } b
            ? [new("No budget set for this year", string.Empty)]
            :
            [
                new("Sponsorship", Money.Euros(b.Sponsorship)),
                new($"Ticket sales ({b.HomeGames} home games, {b.Attendance:N0} at {Money.Euros(b.TicketPrice)})", Money.Euros(b.TicketSales)),
                new("Arena", Money.Euros(-b.ArenaCosts)),
                new("Travel", Money.Euros(-b.TravelCosts)),
                new("Staff wages", Money.Euros(-b.StaffWages)),
                new("Wage budget (players)", Money.Euros(-b.WageBudget)),
                new("Transfer budget", $"{Money.Euros(b.TransferBudget)} ({Money.Euros(data.TransferBudgetLeft ?? 0)} left)"),
            ];
        Income = data.Income.Count == 0 ? [new("Nothing yet", string.Empty)] : [.. data.Income.Select(l => new InfoLine(Name(l.Category), Money.Euros(l.Amount)))];
        Expenditure = data.Expenditure.Count == 0 ? [new("Nothing yet", string.Empty)] : [.. data.Expenditure.Select(l => new InfoLine(Name(l.Category), Money.Euros(l.Amount)))];
        var c = data.PlayerCommitments;
        Commitments =
        [
            new("Player wage bill (a year)", Money.Euros(c.WageBill)),
            new("Staff wage bill (a year)", Money.Euros(data.StaffWageBill)),
            new("Player salary still owed", Money.Euros(c.RemainingSalary)),
            .. c.Periods.Select(p => new InfoLine($"{Money.Date(p.From)} – {Money.Date(p.To)} ({p.Contracts} contracts)", Money.Euros(p.Salary))),
        ];
        Transactions = [.. data.Recent.Select(t => new TransactionRowViewModel(t))];
        Commercial(commercial);
    }

    /// <summary>The health banner, the key figures, the advice and the monthly cash flow.</summary>
    private void Overview(ClubFinanceReport data)
    {
        var o = data.Outlook;
        var wageBudget = data.Club.WageBudget;
        var wageBill = data.PlayerCommitments.WageBill;
        HealthLevel = o?.Health.ToString() ?? string.Empty;
        Health = o?.Health switch
        {
            FinanceHealth.Healthy => "Healthy",
            FinanceHealth.Stable => "Stable, little margin",
            FinanceHealth.Warning => "Warning",
            FinanceHealth.Critical => "Critical",
            _ => string.Empty,
        };
        HealthText = o is null ? string.Empty
            : data.Budget is { } budget
                ? $"Projected year-end balance {Money.Euros(o.ProjectedBalance)} against the board's target of {Money.Euros(budget.MinimumBalance)} ({Signed(o.ProjectedBalance - budget.MinimumBalance)})."
                : $"Projected year-end balance {Money.Euros(o.ProjectedBalance)}.";
        Kpis =
        [
            new("Balance", Money.Euros(data.Club.Balance), data.Result >= 0 ? $"{Money.Euros(data.Result)} profit this year" : $"{Money.Euros(-data.Result)} loss this year", data.Club.Balance < 0 ? "Bad" : string.Empty),
            new("Year-end projection", o is null ? "–" : Money.Euros(o.ProjectedBalance), o is null ? string.Empty : $"+{Money.Euros(o.ProjectedIncome)} / −{Money.Euros(o.ProjectedExpenditure)} still to come",
                o is null ? string.Empty : data.Budget is { } t && o.ProjectedBalance < t.MinimumBalance ? "Bad" : "Good"),
            new("Wage bill", wageBudget > 0 ? $"{wageBill * 100 / wageBudget}% of budget" : Money.Euros(wageBill), $"{Money.Euros(wageBill)} of {Money.Euros(wageBudget)}", wageBill > wageBudget ? "Bad" : "Good"),
            new("Transfer budget left", data.TransferBudgetLeft is { } left ? Money.Euros(left) : "–", data.Budget is { } tb ? $"of {Money.Euros(tb.TransferBudget)}" : string.Empty, data.TransferBudgetLeft < 0 ? "Bad" : string.Empty),
            new("Cash runway", o?.MonthsOfCash is { } months ? $"{months} months" : "Not burning cash", o?.MonthsOfCash is null ? "average of the last three months" : "at the recent rate of loss",
                o?.MonthsOfCash is < 6 ? "Bad" : o?.MonthsOfCash is null ? "Good" : string.Empty),
        ];
        Advice = o?.Advice ?? [];
        var flows = o?.Months ?? [];
        var scale = Math.Max(1, flows.Count == 0 ? 1 : flows.Max(m => Math.Max(m.Income, m.Expenditure)));
        Months =
        [
            .. flows.Select(m => new MonthRow(
                new DateOnly(m.Year, m.Month, 1).ToString("MMM yyyy", CultureInfo.CurrentCulture),
                Money.Euros(m.Income),
                Money.Euros(m.Expenditure),
                Signed(m.Net),
                MonthRow.MaxBar * m.Income / scale,
                MonthRow.MaxBar * m.Expenditure / scale,
                m.Net >= 0)),
        ];
    }

    private void Commercial(CommercialView? view)
    {
        _loading = true;
        try
        {
            if (view is null)
            {
                PricingOptions = [];
                SelectedPricing = null;
                Projects = [];
                NamingRights = string.Empty;
                CanSignNamingRights = false;
                return;
            }

            PricingOptions =
            [
                .. Enum.GetValues<TicketPricing>().Select(p => new PricingOption(p,
                    $"{Name(p)} · {Money.Euros(view.TicketPrices[p])} a ticket · {view.Attendances[p]:N0} fans · {Reputation(CommercialRules.Pricing(p).ReputationPerSeason)}")),
            ];
            SelectedPricing = PricingOptions.FirstOrDefault(p => p.Pricing == view.Pricing);
        }
        finally
        {
            _loading = false;
        }

        Projects =
        [
            .. view.Projects.Select(p => new ProjectRow(
                p.Project,
                Name(p.Project),
                $"Level {p.Level}/{p.MaxLevel}",
                p.Project == CommercialProject.ArenaExpansion
                    ? $"{p.CurrentIncome:N0} seats{(p.NextCost is null ? string.Empty : $" → {p.NextIncome:N0}")}"
                    : $"{Money.Euros(p.CurrentIncome)} {p.IncomeUnit}{(p.NextCost is null ? string.Empty : $" → {Money.Euros(p.NextIncome)}")}",
                p.NextCost is { } cost ? Money.Euros(cost) : p.Level >= p.MaxLevel ? "Complete" : "Not possible",
                p.NextCost is { } price && price <= view.Club.Balance)),
        ];
        NamingRights = view.NamingRightsActive
            ? $"The arena's name is sold until {Money.Date(view.NamingRightsUntil!.Value)}."
            : $"Sell the arena's name for {CommercialRules.NamingRightsYears} years: {Money.Euros(view.NamingRightsOffer)} a month ({Money.Euros(view.NamingRightsOffer * 12)} a year); fans dislike it (−{CommercialRules.NamingRightsReputationCost} reputation).";
        CanSignNamingRights = !view.NamingRightsActive;
    }

    private static string Reputation(int points) => points switch
    {
        > 0 => $"+{points} reputation a season",
        < 0 => $"{points} reputation a season",
        _ => "no effect on fans",
    };

    private static string Signed(long amount) => amount >= 0 ? $"+{Money.Euros(amount)}" : $"−{Money.Euros(-amount)}";

    async partial void OnClubIdChanged(ClubId? value) => await RefreshAsync();

    async partial void OnSelectedPricingChanged(PricingOption? value)
    {
        if (_loading || value is null || ClubId is not { } club)
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _finances.SetTicketPricingAsync(club, value.Pricing);
            return $"Ticket pricing set to {Name(value.Pricing).ToLowerInvariant()}: it applies from the next home game.";
        });
    }

    [RelayCommand]
    private Task InvestAsync(ProjectRow? row) => RunAsync(async () =>
    {
        if (row is null || ClubId is not { } club)
        {
            return null;
        }

        var cost = await _finances.InvestAsync(club, row.Project);
        return $"{row.Name} upgraded for {Money.Euros(cost)}.";
    });

    [RelayCommand(CanExecute = nameof(CanSignNamingRights))]
    private Task SignNamingRightsAsync() => RunAsync(async () =>
    {
        if (ClubId is not { } club)
        {
            return null;
        }

        var monthly = await _finances.SignNamingRightsAsync(club);
        return $"Naming-rights deal signed: {Money.Euros(monthly)} a month for {CommercialRules.NamingRightsYears} years.";
    });

    private async Task RunAsync(Func<Task<string?>> action)
    {
        try
        {
            var done = await action();
            if (_reloadAll is not null)
            {
                await _reloadAll();
            }
            else
            {
                await RefreshAsync();
            }

            Message = done;
            IsError = false;
        }
        catch (DomainException ex)
        {
            Message = ex.Message;
            IsError = true;
        }
    }
}
