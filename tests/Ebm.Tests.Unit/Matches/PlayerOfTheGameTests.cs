using Ebm.Domain.Matches;

namespace Ebm.Tests.Unit.Matches;

public sealed class PlayerOfTheGameTests
{
    private sealed record Line(string Name, BoxScore Box);

    // 30 minutes, 10-10 two-pointers, a rebound: game score 17.3 → rating 7.8.
    private static readonly Line Star = new("Star", new BoxScore { Minutes = 30, TwoPointMade = 10, TwoPointAttempted = 10, DefensiveRebounds = 1 });

    // The same with a turnover: game score 16 → rating 8.0.
    private static readonly Line Close = new("Close", new BoxScore { Minutes = 30, TwoPointMade = 10, TwoPointAttempted = 10, Turnovers = 1 });

    private static readonly Line Quiet = new("Quiet", new BoxScore { Minutes = 20, TwoPointMade = 1, TwoPointAttempted = 6, PersonalFouls = 3 });

    [Fact]
    public void Picks_the_highest_rating()
    {
        var (star, close) = (GameRating.Of(Star.Box)!.Value, GameRating.Of(Close.Box)!.Value);
        Assert.InRange(star - close, 0.1, 0.4); // close enough for the winner bonus to decide
        Assert.Same(Star, GameRating.PlayerOfTheGame([Quiet, Star], [Close], 80, 80, l => l.Box));
    }

    [Fact]
    public void The_winner_bonus_decides_close_calls()
    {
        // Home loses: the away player's rating + 0.5 beats the home player's slightly higher one.
        Assert.Same(Close, GameRating.PlayerOfTheGame([Star], [Close], 70, 75, l => l.Box));
        Assert.Same(Star, GameRating.PlayerOfTheGame([Star], [Close], 75, 70, l => l.Box));
    }

    [Fact]
    public void No_players_means_no_player_of_the_game()
    {
        Assert.Null(GameRating.PlayerOfTheGame(Array.Empty<Line>(), Array.Empty<Line>(), 0, 0, l => l.Box));
        Assert.Null(GameRating.PlayerOfTheGame([new Line("Bench", new BoxScore())], [], 70, 60, l => l.Box));
    }
}
