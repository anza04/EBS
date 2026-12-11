using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;
using Ebm.Domain.Players.Ratings;

namespace Ebm.Tests.Unit.Matches;

public sealed class MatchOutlookTests
{
    private static readonly DateOnly Day = new(2026, 11, 15);

    [Fact]
    public void The_stronger_team_is_the_favourite_with_the_lower_odds()
    {
        var strong = SimulationTeams.Team("Strong", 75, 1);
        var weak = SimulationTeams.Team("Weak", 50, 2);

        var outlook = MatchOutlook.Of(weak, strong, Day, neutral: false);

        Assert.True(outlook.HomeWinChance < 0.5);
        Assert.True(outlook.AwayOdds < outlook.HomeOdds);
        Assert.True(outlook.HomeOdds > 1);
        Assert.True(outlook.AwayOdds > 1);
    }

    [Fact]
    public void Equal_teams_are_even_on_a_neutral_court_and_the_home_court_tips_it()
    {
        var sheet = SimulationTeams.Team("Same", 60, 3);

        var neutral = MatchOutlook.Of(sheet, sheet, Day, neutral: true);
        var home = MatchOutlook.Of(sheet, sheet, Day, neutral: false);

        Assert.Equal(0.5, neutral.HomeWinChance, 6);
        Assert.Equal(neutral.HomeOdds, neutral.AwayOdds);
        Assert.True(home.HomeWinChance > 0.5);
        Assert.True(home.HomeOdds < home.AwayOdds);
    }

    [Fact]
    public void The_key_player_is_the_best_rated_core_player_in_form_today()
    {
        var sheet = SimulationTeams.Team("Club", 60, 4);
        var calculator = PlayerRatingCalculator.Default;

        var star = MatchOutlook.Of(sheet, SimulationTeams.Team("Other", 60, 5), Day, neutral: false).HomeStar;

        Assert.NotNull(star);
        Assert.Contains(sheet.Core, p => p.Player == star.Player);
        var best = sheet.Core.Max(p => calculator.Evaluate(p.Player).Overall + (0.5 * PlayerForm.Trend(p.Player, Day)));
        Assert.Equal(best, star.Overall + (0.5 * star.Form), 6);
        Assert.Equal(calculator.Evaluate(star.Player).Overall, star.Overall);
    }
}
