using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;

namespace Ebm.Tests.Unit.Matches;

/// <summary>Game ratings 1–10 (docs/MATCH_ENGINE.md §12.5).</summary>
public sealed class GameRatingTests
{
    [Fact]
    public void A_player_who_did_not_play_has_no_rating() =>
        Assert.Null(GameRating.Of(new BoxScore()));

    [Fact]
    public void An_efficient_thirty_point_game_is_a_star_night()
    {
        var star = new BoxScore
        {
            Minutes = 32,
            TwoPointMade = 9,
            TwoPointAttempted = 13,
            ThreePointMade = 3,
            ThreePointAttempted = 6,
            FreeThrowMade = 3,
            FreeThrowAttempted = 4,
            DefensiveRebounds = 5,
            Assists = 4,
            Steals = 1,
            Turnovers = 2,
            PersonalFouls = 2,
            PointsFor = 80,
            PointsAgainst = 68,
        };

        Assert.True(GameRating.Of(star) >= 8.5, $"{GameRating.Of(star)}");
    }

    [Fact]
    public void A_poor_shooting_game_with_turnovers_rates_below_five()
    {
        var poor = new BoxScore
        {
            Minutes = 24,
            TwoPointMade = 2,
            TwoPointAttempted = 7,
            ThreePointAttempted = 3,
            DefensiveRebounds = 2,
            Turnovers = 4,
            PersonalFouls = 3,
            PointsFor = 40,
            PointsAgainst = 50,
        };

        Assert.True(GameRating.Of(poor) < 5, $"{GameRating.Of(poor)}");
    }

    [Fact]
    public void Ratings_stay_between_one_and_ten()
    {
        var monster = new BoxScore { Minutes = 40, TwoPointMade = 25, TwoPointAttempted = 25, Assists = 20, DefensiveRebounds = 20, PointsFor = 140, PointsAgainst = 60 };
        var disaster = new BoxScore { Minutes = 40, TwoPointAttempted = 30, Turnovers = 15, PersonalFouls = 5, PointsFor = 40, PointsAgainst = 120 };

        Assert.Equal(10, GameRating.Of(monster)!.Value);
        Assert.Equal(1, GameRating.Of(disaster)!.Value);
    }

    [Fact]
    public void An_ordinary_game_rates_about_six_on_average()
    {
        var lines = Enumerable.Range(0, 40)
            .Select(i => new MatchSimulation(new MatchSetup(SimulationTeams.Team("Home", 60, i * 2), SimulationTeams.Team("Away", 60, (i * 2) + 1), i)).RunToEnd())
            .SelectMany(r => r.HomeLines.Concat(r.AwayLines))
            .Select(l => l.ToBoxScore())
            .Where(b => b.Minutes >= 10)
            .ToList();

        var mean = lines.Sum(b => GameRating.Of(b)!.Value * b.Minutes) / lines.Sum(b => b.Minutes);

        Assert.InRange(mean, 5, 7);
    }

    [Fact]
    public void The_player_of_the_game_prefers_the_winning_side_on_a_tie()
    {
        var line = new BoxScore { Minutes = 30, TwoPointMade = 8, TwoPointAttempted = 14, DefensiveRebounds = 6, Assists = 3 };
        var home = new[] { ("Home star", line) };
        var away = new[] { ("Away star", line) };

        var best = GameRating.PlayerOfTheGame(home.Select(x => new Holder(x.Item1, x.line)), away.Select(x => new Holder(x.Item1, x.line)), 70, 75, h => h.Box);

        Assert.Equal("Away star", best?.Name);
    }

    private sealed record Holder(string Name, BoxScore Box);
}
