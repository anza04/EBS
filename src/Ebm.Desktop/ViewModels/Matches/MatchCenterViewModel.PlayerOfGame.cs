using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ebm.Desktop.ViewModels.Players;
using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;
using Ebm.Services.Matches;

namespace Ebm.Desktop.ViewModels.Matches;

/// <summary>The player of the game card of a finished match (docs/MATCH_ENGINE.md §12.5).</summary>
public sealed record PlayerOfGameView(string Player, string Team, string? FaceUrl, string Rating, string StatLine)
{
    public string FaceInitials => PlayerFaceText.Initials(Player);
}

public sealed partial class MatchCenterViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlayerOfGame))]
    private PlayerOfGameView? _playerOfGame;

    public bool HasPlayerOfGame => PlayerOfGame is not null;

    /// <summary>Picks the player of the game of a finished live match (none while it is still going).</summary>
    private void UpdatePlayerOfGame(MatchSimulation sim)
    {
        if (!sim.IsFinished)
        {
            PlayerOfGame = null;
            return;
        }

        static (string Player, string? Face, BoxScore Box, string Team) Row(PlayerLine l, string team) => (l.Player.FullName, l.Player.FaceUrl, l.ToBoxScore(), team);
        SetPlayerOfGame(
            [.. sim.Lines(TeamSide.Home).Select(l => Row(l, HomeName))],
            [.. sim.Lines(TeamSide.Away).Select(l => Row(l, AwayName))],
            sim.HomeScore,
            sim.AwayScore);
    }

    /// <summary>Picks the player of the game of a stored report.</summary>
    private void UpdatePlayerOfGame(MatchReport report) =>
        SetPlayerOfGame(
            [.. report.HomeLines.Select(l => (l.Player, l.FaceUrl, l.BoxScore, report.Home.Name))],
            [.. report.AwayLines.Select(l => (l.Player, l.FaceUrl, l.BoxScore, report.Away.Name))],
            report.Match.HomeScore,
            report.Match.AwayScore);

    private void SetPlayerOfGame(
        IReadOnlyList<(string Player, string? Face, BoxScore Box, string Team)> home,
        IReadOnlyList<(string Player, string? Face, BoxScore Box, string Team)> away,
        int homeScore,
        int awayScore)
    {
        var best = GameRating.PlayerOfTheGame(home.Select(r => new Candidate(r)), away.Select(r => new Candidate(r)), homeScore, awayScore, c => c.Row.Box);
        if (best is null)
        {
            PlayerOfGame = null;
            return;
        }

        var (player, face, box, team) = best.Row;
        var rating = (GameRating.Of(box) ?? 0).ToString("0.0", CultureInfo.InvariantCulture);
        PlayerOfGame = new PlayerOfGameView(player, team, face, rating, StatLine(box));
        Report = [.. Report, new InfoLine("Player of the game", $"{player} ({team}) · {rating} · {PlayerOfGame.StatLine}")];
    }

    /// <summary>"28 pts · 9 reb · 5 ast · 11-17 FG".</summary>
    private static string StatLine(BoxScore b) =>
        $"{b.Points} pts · {b.Rebounds} reb · {b.Assists} ast · {b.TwoPointMade + b.ThreePointMade}-{b.TwoPointAttempted + b.ThreePointAttempted} FG";

    /// <summary>Reference wrapper: <see cref="GameRating.PlayerOfTheGame{T}"/> works on classes.</summary>
    private sealed record Candidate((string Player, string? Face, BoxScore Box, string Team) Row);
}
