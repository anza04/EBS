using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Finances;

namespace Ebm.Tests.Unit.Finances;

/// <summary>Ticket pricing and commercial investments (docs/FINANCES.md §8).</summary>
public sealed class CommercialRulesTests
{
    private static readonly FinanceModel Model = FinanceModel.Default;

    [Fact]
    public void Higher_prices_earn_more_per_game_but_draw_fewer_fans_and_cost_reputation()
    {
        Assert.Equal(Model.TicketPrice(50), Model.TicketPrice(50, TicketPricing.Normal));
        Assert.Equal(Model.Attendance(50, 5_000), Model.Attendance(50, 5_000, pricing: TicketPricing.Normal));

        var pricings = Enum.GetValues<TicketPricing>();
        var prices = pricings.Select(p => Model.TicketPrice(50, p)).ToList();
        var crowds = pricings.Select(p => Model.Attendance(50, 5_000, pricing: p)).ToList();
        var sales = pricings.Select(p => Model.TicketSales(50, 5_000, pricing: p)).ToList();
        Assert.Equal(prices.Order(), prices);
        Assert.Equal(crowds.OrderDescending(), crowds);
        Assert.Equal(sales.Order(), sales);
        Assert.True(CommercialRules.Pricing(TicketPricing.VeryLow).ReputationPerSeason > 0);
        Assert.True(CommercialRules.Pricing(TicketPricing.VeryHigh).ReputationPerSeason < 0);

        // Cheap tickets cannot fill more than the arena.
        Assert.Equal(5_000, Model.Attendance(100, 5_000, bigGame: true, pricing: TicketPricing.VeryLow));
    }

    [Fact]
    public void Investments_cost_more_for_bigger_clubs_and_pay_back_within_a_few_years()
    {
        foreach (var project in new[] { CommercialProject.Merchandise, CommercialProject.Hospitality })
        {
            Assert.True(CommercialRules.UpgradeCost(project, 1, 90, 5_000) > CommercialRules.UpgradeCost(project, 1, 30, 5_000));
            Assert.True(CommercialRules.UpgradeCost(project, 2, 50, 5_000) > CommercialRules.UpgradeCost(project, 1, 50, 5_000));
        }

        Assert.Equal(0, CommercialRules.MerchandiseMonthly(0, 80));
        Assert.True(CommercialRules.MerchandiseMonthly(2, 50) > CommercialRules.MerchandiseMonthly(1, 50));
        var yearly = CommercialRules.MerchandiseMonthly(1, 50) * 12;
        Assert.InRange(CommercialRules.UpgradeCost(CommercialProject.Merchandise, 1, 50, 5_000) / (double)yearly, 1.0, 4.0);
        Assert.True(CommercialRules.HospitalityPerGame(1, 50, bigGame: true) > CommercialRules.HospitalityPerGame(1, 50));

        Assert.Equal(500, CommercialRules.ExpansionSeats(3_000));
        Assert.Equal(1_200, CommercialRules.ExpansionSeats(12_000));
        Assert.True(CommercialRules.UpgradeCost(CommercialProject.ArenaExpansion, 2, 50, 5_000) > CommercialRules.UpgradeCost(CommercialProject.ArenaExpansion, 1, 50, 5_000));
    }

    [Fact]
    public void A_club_builds_each_project_up_to_its_highest_level()
    {
        var deal = new ClubCommercial(ClubCommercialId.New(), ClubId.New());
        Assert.Equal(TicketPricing.Normal, deal.TicketPricing);
        for (var i = 0; i < CommercialRules.MaxLevel(CommercialProject.Merchandise); i++)
        {
            deal.Upgrade(CommercialProject.Merchandise);
        }

        Assert.Equal(3, deal.MerchandiseLevel);
        Assert.Throws<DomainValidationException>(() => deal.Upgrade(CommercialProject.Merchandise));

        var day = new DateOnly(2026, 10, 1);
        Assert.False(deal.HasNamingRights(day));
        deal.SignNamingRights(day.AddYears(3).AddDays(-1), 20_000);
        Assert.True(deal.HasNamingRights(day.AddYears(3).AddDays(-1)));
        Assert.False(deal.HasNamingRights(day.AddYears(3)));
    }
}
