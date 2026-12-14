using Ebm.Domain.Clubs;
using Ebm.Domain.Competitions.Engine;
using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;

namespace Ebm.Tests.Unit.Matches;

/// <summary>What a game means (docs/MATCH_ENGINE.md §12.9).</summary>
public sealed class MatchStakesTests
{
    private static readonly ClubId H = ClubId.New();
    private static readonly ClubId A = ClubId.New();
    private static readonly ClubId X = ClubId.New();

    private static StakesContext Context(FixtureStage stage = FixtureStage.RegularSeason, int round = 1, int game = 1, params PastGame[] played) =>
        new(H, A, "Milano", "Bologna", stage, round, game, played);

    private static PastGame Game(ClubId home, ClubId away, int hs, int aws, FixtureStage stage = FixtureStage.RegularSeason, int round = 1) =>
        new(home, away, hs, aws, stage, round);

    [Fact]
    public void A_plain_game_has_no_stakes() => Assert.Empty(MatchStakes.Of(Context()));

    [Fact]
    public void Clubs_from_the_same_city_play_a_derby()
    {
        var stake = Assert.Single(MatchStakes.Of(Context() with { HomeCity = "Milano", AwayCity = "milano" }));
        Assert.Contains("derby", stake.Headline);
    }

    [Fact]
    public void A_playoff_game_reads_the_series()
    {
        var closeout = MatchStakes.Of(Context(FixtureStage.Playoffs, 1, 3, Game(H, A, 80, 70, FixtureStage.Playoffs), Game(H, A, 85, 75, FixtureStage.Playoffs)) with { BestOf = 5 });
        Assert.Contains("Milano can close out the series, Bologna face elimination", closeout[0].Headline);

        var decider = MatchStakes.Of(Context(FixtureStage.Playoffs, 1, 3, Game(H, A, 80, 70, FixtureStage.Playoffs), Game(A, H, 85, 75, FixtureStage.Playoffs)) with { BestOf = 3 });
        Assert.Contains("winner takes the series", decider[0].Headline);
    }

    [Fact]
    public void A_cup_second_leg_recalls_the_first()
    {
        var stakes = MatchStakes.Of(Context(FixtureStage.Cup, 2, 2, Game(A, H, 90, 81, FixtureStage.Cup, 2)));
        Assert.Equal("Cup second leg: Bologna lead the tie by 9.", stakes[0].Headline);
    }

    [Fact]
    public void First_against_second_is_a_top_of_the_table_clash()
    {
        var table = new List<StandingRow> { new(1, H, 10, 9, 1, 0, 0, 18), new(2, A, 10, 8, 2, 0, 0, 16), new(3, X, 10, 5, 5, 0, 0, 10) };
        Assert.Contains(MatchStakes.Of(Context() with { Table = table }), s => s.Headline.StartsWith("Top of the table", StringComparison.Ordinal));
    }

    [Fact]
    public void A_club_just_outside_the_cut_is_in_a_playoff_race()
    {
        var table = new List<StandingRow> { new(1, X, 10, 9, 1, 0, 0, 18), new(2, H, 10, 6, 4, 0, 0, 12), new(3, A, 10, 5, 5, 0, 0, 10) };
        var stakes = MatchStakes.Of(Context() with { Table = table, PlayoffCut = 2 });
        Assert.Contains(stakes, s => s.Headline == "Playoff race: Bologna sit 3rd, a win behind the last playoff place.");
        Assert.Contains(stakes, s => s.Headline == "Playoff race: Milano cling to 2nd place.");
    }

    [Fact]
    public void A_heavy_defeat_makes_a_revenge_game_and_streaks_are_noted()
    {
        var stakes = MatchStakes.Of(Context(played:
        [
            Game(H, A, 70, 90),
            Game(H, X, 80, 70), Game(X, H, 70, 80), Game(H, X, 80, 70), Game(X, H, 70, 80),
        ]));
        Assert.Contains(stakes, s => s.Headline == "Revenge game: Milano lost the last meeting by 20.");
        Assert.Contains(stakes, s => s.Headline == "Milano have won 4 in a row." && s.Reminder.Contains("5th", StringComparison.Ordinal));
    }

    [Fact]
    public void At_most_three_stakes_are_kept_knockout_first()
    {
        var stakes = MatchStakes.Of(Context(FixtureStage.PlayIn, played: [Game(H, A, 60, 90)]) with { HomeCity = "Roma", AwayCity = "Roma" });
        Assert.Equal(3, stakes.Count);
        Assert.StartsWith("Play-in", stakes[0].Headline, StringComparison.Ordinal);
    }

    [Fact]
    public void The_commentary_recalls_the_stakes_in_the_fourth_quarter()
    {
        var setup = new MatchSetup(SimulationTeams.Team("Home", 60, 1), SimulationTeams.Team("Away", 60, 8), 1) { Stakes = [new("Derby.", "Bragging rights on the line.")] };
        var sim = new MatchSimulation(setup, SimulationMode.Commentary);
        sim.RunToEnd();
        Assert.Contains(sim.Events, e => e.Period == 4 && e.Text == "Bragging rights on the line.");
    }
}
