using Ebm.Domain.Countries;
using Ebm.Domain.Players;

namespace Ebm.Tests.Unit.Players;

public sealed class PlayerFormTests
{
    private static readonly DateOnly Day = new(2026, 11, 3);

    private static Player NewPlayer(int consistency = 60, int born = 1996)
    {
        var attributes = PlayerAttributes.Uniform(60).With(PlayerAttribute.Consistency, consistency);
        return new Player(PlayerId.New(), "Luca", "Test", new DateOnly(born, 3, 1), CountryId.New(), 200, 95, Position.SmallForward, attributes);
    }

    private static double StandardDeviation(IReadOnlyCollection<double> values)
    {
        var mean = values.Average();
        return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Count);
    }

    [Fact]
    public void Season_and_streak_are_stable_for_a_player_and_a_day()
    {
        var player = NewPlayer();

        Assert.Equal(PlayerForm.Season(player, Day), PlayerForm.Season(player, Day.AddDays(60)));
        Assert.Equal(PlayerForm.Trend(player, Day), PlayerForm.Trend(player, Day));
        Assert.NotEqual(PlayerForm.Season(player, Day), PlayerForm.Season(player, Day.AddYears(1)));
    }

    [Fact]
    public void Streaks_drift_slowly_and_last_weeks()
    {
        var player = NewPlayer(consistency: 20);
        var days = Enumerable.Range(0, 365).Select(d => PlayerForm.Streak(player, Day.AddDays(d))).ToList();

        Assert.True(days.Zip(days.Skip(1)).All(p => Math.Abs(p.First - p.Second) < 2.5), "form never jumps from one day to the next");
        Assert.True(days.Max() - days.Min() > 4, "a season holds both hot and cold spells");
    }

    [Fact]
    public void Inconsistent_players_swing_more_and_lesser_players_get_breakout_seasons()
    {
        var steady = Enumerable.Range(0, 2000).Select(_ => NewPlayer(consistency: 95)).ToList();
        var erratic = Enumerable.Range(0, 2000).Select(_ => NewPlayer(consistency: 15)).ToList();
        var random = new Random(7);

        Assert.True(StandardDeviation([.. erratic.Select(p => PlayerForm.Trend(p, Day))]) > 1.15 * StandardDeviation([.. steady.Select(p => PlayerForm.Trend(p, Day))]));
        Assert.True(StandardDeviation([.. erratic.Select(p => PlayerForm.Game(p, random))]) > 1.5 * StandardDeviation([.. steady.Select(p => PlayerForm.Game(p, random))]));

        // Around one player in ten has a season well above his level; the average stays at zero.
        var seasons = erratic.Select(p => PlayerForm.Season(p, Day)).ToList();
        Assert.InRange(seasons.Count(s => s >= 6) / (double)seasons.Count, 0.04, 0.2);
        Assert.InRange(seasons.Average(), -0.2, 1.2);
    }

    [Fact]
    public void Form_moves_skill_attributes_only_and_stays_in_range()
    {
        var attributes = PlayerAttributes.Uniform(95).With(PlayerAttribute.Speed, 40);

        var hot = PlayerForm.Apply(attributes, 9.6);
        var cold = PlayerForm.Apply(attributes, -30);

        Assert.Equal(100, hot.ThreePoint);
        Assert.Equal(40, hot.Speed);
        Assert.Equal(95 - (int)PlayerForm.MaxTotal, cold.Passing);
        Assert.Same(attributes, PlayerForm.Apply(attributes, 0.2));
    }

    [Theory]
    [InlineData(8, "on fire")]
    [InlineData(3, "in form")]
    [InlineData(0, "steady")]
    [InlineData(-4, "out of form")]
    [InlineData(-9, "slumping")]
    public void Form_is_described_in_words(double form, string words) => Assert.Equal(words, PlayerForm.Describe(form));
}
