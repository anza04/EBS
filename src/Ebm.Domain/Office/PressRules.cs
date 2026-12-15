using Ebm.Domain.Players;

namespace Ebm.Domain.Office;

/// <summary>Before or after a game.</summary>
public enum PressMoment
{
    PreMatch,
    PostMatch,
}

/// <summary>What a press question is about.</summary>
public enum PressTopic
{
    Opponent,
    Derby,
    BigGame,
    WinningStreak,
    LosingStreak,
    JobSecurity,
    UnhappyPlayer,
    Win,
    Loss,
    HeavyLoss,
}

/// <summary>The tone of an answer.</summary>
public enum PressTone
{
    Confident,
    Respectful,
    Deflect,
    Protective,
    Critical,
    Passionate,
    Blame,
    Humble,
}

/// <summary>
/// What an answer does (docs/OFFICE.md §4): morale of the squad, of the player asked about and (before the game) of
/// the opponent's squad, the board's confidence and the manager's reputation.
/// </summary>
public sealed record PressEffect(int Team = 0, int Player = 0, int Opponent = 0, int Board = 0, int Reputation = 0)
{
    public string Describe()
    {
        List<string> parts = [];
        Add(Team, "squad morale");
        Add(Player, "his morale");
        Add(Opponent, "opponent fired up", "opponent relaxed");
        Add(Board, "board");
        Add(Reputation, "your reputation");
        return parts.Count == 0 ? "No effect" : string.Join(" · ", parts);

        void Add(int value, string what, string? negative = null)
        {
            if (value != 0)
            {
                parts.Add(negative is null ? $"{what} {value:+0;-0}" : value > 0 ? what : negative);
            }
        }
    }
}

public sealed record PressOption(PressTone Tone, string Answer, string Reaction, PressEffect Effect);

public sealed record PressQuestion(PressTopic Topic, string Question, IReadOnlyList<PressOption> Options)
{
    /// <summary>The player the question is about, if any.</summary>
    public PlayerId? Player { get; init; }

    public PressOption Option(PressTone tone) => Options.FirstOrDefault(o => o.Tone == tone)
        ?? throw new Common.DomainValidationException("That answer is not one of the options.");
}

/// <summary>A named player for a question.</summary>
public sealed record PressPlayer(PlayerId Id, string Name);

/// <summary>Everything the reporters ask about.</summary>
/// <param name="Streak">Wins (positive) or defeats (negative) in a row before this question.</param>
/// <param name="Won">After the game: whether the club won; <c>null</c> before it.</param>
public sealed record PressContext(
    PressMoment Moment,
    string Club,
    string Opponent,
    bool Derby,
    bool BigGame,
    bool? Won,
    int Margin,
    int Streak,
    int BoardConfidence)
{
    public PressPlayer? Unhappy { get; init; }

    /// <summary>The club's best player of the game (after it).</summary>
    public PressPlayer? Star { get; init; }

    /// <summary>The opponent's free throws minus the club's (after it).</summary>
    public int FreeThrowGap { get; init; }
}

/// <summary>The reporters' questions and the effect of each answer (docs/OFFICE.md §4). Pure.</summary>
public static class PressRules
{
    public const int MaxQuestions = 2;

    public const int StreakLength = 3;

    public const int HeavyMargin = 20;

    /// <summary>Morale change of a player from a squad-wide effect: hard workers shrug off criticism (×0.7 at work rate 100, ×1.3 at 0).</summary>
    public static int PlayerShare(int change, int workRate) =>
        change >= 0 ? change : (int)Math.Round(change * (1.3 - (0.6 * Math.Clamp(workRate, 0, 100) / 100.0)), MidpointRounding.AwayFromZero);

    public static IReadOnlyList<PressQuestion> Questions(PressContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        List<PressQuestion> list = [];
        if (c.Moment == PressMoment.PreMatch)
        {
            if (c.BoardConfidence <= BoardRules.WarningConfidence)
            {
                list.Add(JobSecurity(c));
            }

            list.Add(c.Derby ? Derby(c)
                : c.BigGame ? BigGame(c)
                : c.Streak <= -StreakLength ? LosingStreak(c)
                : c.Streak >= StreakLength + 1 ? WinningStreak(c)
                : Opponent(c));
        }
        else
        {
            list.Add(c.Won == true ? Win(c) : c.Margin <= -HeavyMargin ? HeavyLoss(c) : Loss(c));
            if (c.Won == false && c.BoardConfidence <= BoardRules.WarningConfidence)
            {
                list.Add(JobSecurity(c));
            }
        }

        if (c.Unhappy is { } unhappy)
        {
            list.Add(Unhappy(c, unhappy));
        }

        return [.. list.Take(MaxQuestions)];
    }

    private static PressQuestion JobSecurity(PressContext c) => new(
        PressTopic.JobSecurity,
        c.Moment == PressMoment.PreMatch ? "There are rumours the board is losing patience. Is your job on the line?" : "Another defeat. Do you still have the board's backing?",
        [
            new(PressTone.Confident, "I have the full support of the board.", "The board does not like being spoken for.", new(Team: 1, Board: -2)),
            new(PressTone.Deflect, "My focus is only on the next game.", "A safe answer. Nobody learns anything.", new()),
            new(PressTone.Passionate, "Judge me at the end of the season. These players will turn it around.", "The dressing room loves it; the board notes the defiance.", new(Team: 2, Board: -1, Reputation: 1)),
        ]);

    private static PressQuestion Derby(PressContext c) => new(
        PressTopic.Derby,
        $"It's the derby against {c.Opponent}. What does this game mean?",
        [
            new(PressTone.Confident, "This city is ours, and tonight we prove it.", $"Your players are pumped, but the quote is on {c.Opponent}'s dressing-room wall.", new(Team: 2, Opponent: 3, Reputation: 1)),
            new(PressTone.Passionate, "It's the game of the year for our fans. We play for them.", "The fans love it and so does the board.", new(Team: 1, Board: 1)),
            new(PressTone.Respectful, "Great club, great rivalry. Same two points as any other game.", "Calm and respectful. Nobody gets fired up.", new()),
        ]);

    private static PressQuestion BigGame(PressContext c) => new(
        PressTopic.BigGame,
        $"Huge game against {c.Opponent}. Can your team handle the pressure?",
        [
            new(PressTone.Confident, "We were built for nights like this.", "Your players stand a little taller.", new(Team: 2, Opponent: 1)),
            new(PressTone.Humble, "Pressure is a privilege. We'll enjoy it.", "A measured answer that settles the nerves.", new(Team: 1)),
            new(PressTone.Respectful, $"{c.Opponent} are the favourites. All the pressure is on them.", $"Clever: it plants a seed of doubt in {c.Opponent}.", new(Team: -1, Opponent: -2)),
        ]);

    private static PressQuestion WinningStreak(PressContext c) => new(
        PressTopic.WinningStreak,
        $"{c.Streak} wins in a row. Can anyone stop {c.Club}?",
        [
            new(PressTone.Confident, "If we play our game, no.", $"Bold. {c.Opponent} have something to prove now.", new(Team: 1, Opponent: 2, Reputation: 1)),
            new(PressTone.Humble, "Every game is hard. The streak means nothing tonight.", "Feet on the ground. The board likes it.", new(Team: 1, Board: 1)),
        ]);

    private static PressQuestion LosingStreak(PressContext c) => new(
        PressTopic.LosingStreak,
        $"{-c.Streak} defeats in a row. What has to change?",
        [
            new(PressTone.Protective, "I trust these players completely. We'll come out of it together.", "The squad appreciates the support. The board wanted more.", new(Team: 3, Board: -1)),
            new(PressTone.Critical, "Some players need to look in the mirror.", "The board likes the demand; the dressing room does not.", new(Team: -3, Board: 2)),
            new(PressTone.Deflect, "Results will come if we keep working.", "Nothing new. The reporters move on.", new()),
        ]);

    private static PressQuestion Opponent(PressContext c) => new(
        PressTopic.Opponent,
        $"How do you see the game against {c.Opponent}?",
        [
            new(PressTone.Confident, "We're the better team and we should win.", $"Your players like it. So does {c.Opponent}'s coach, who pins it up for his team.", new(Team: 2, Opponent: 2)),
            new(PressTone.Respectful, $"{c.Opponent} are well coached. We'll need our best.", "Respectful and sensible.", new(Board: 1)),
            new(PressTone.Deflect, "We focus on ourselves, not the opponent.", "A routine answer.", new()),
        ]);

    private static PressQuestion Win(PressContext c) => new(
        PressTopic.Win,
        $"A win over {c.Opponent}. What pleased you most?",
        [
            new(PressTone.Passionate, "The effort. Everybody did their job tonight.", "The whole squad shares the credit.", new(Team: 2)),
            c.Star is { } star
                ? new PressOption(PressTone.Confident, $"{star.Name} was outstanding. That's a special player.", $"{star.Name} is delighted; a few teammates would have liked a mention.", new(Team: -1, Player: 5))
                : new PressOption(PressTone.Confident, "We showed the league who we are.", "Confident words. Rivals take note.", new(Team: 1, Reputation: 1)),
            new(PressTone.Critical, "Honestly? We can be much better than that.", "The board likes the standards; the players hoped for a smile.", new(Team: -1, Board: 2)),
        ])
    {
        Player = c.Star?.Id,
    };

    private static PressQuestion Loss(PressContext c) => new(
        PressTopic.Loss,
        $"A defeat against {c.Opponent}. What went wrong?",
        [
            new(PressTone.Protective, "That one is on me. The players gave everything.", "The squad feels protected. The board does not love the admission.", new(Team: 2, Board: -2)),
            new(PressTone.Critical, "The effort was not acceptable.", "The board nods; the players feel hung out to dry.", new(Team: -3, Board: 1)),
            c.FreeThrowGap >= 8
                ? new PressOption(PressTone.Blame, $"Look at the free throws: {c.FreeThrowGap} more for them. Draw your own conclusions.", "The fans agree. The federation and the board are less amused.", new(Team: 1, Board: -1, Reputation: -1))
                : new PressOption(PressTone.Deflect, "We'll watch the tape and move on.", "Nothing to see here.", new()),
        ]);

    private static PressQuestion HeavyLoss(PressContext c) => new(
        PressTopic.HeavyLoss,
        $"Beaten by {-c.Margin}. Is this embarrassing?",
        [
            new(PressTone.Humble, "Yes. I apologise to our fans.", "The fans and the board appreciate the honesty.", new(Team: -1, Board: 1)),
            new(PressTone.Protective, "One bad night doesn't define this team.", "The squad is grateful; the board is not convinced.", new(Team: 2, Board: -3)),
            new(PressTone.Critical, "Some of them won't wear this shirt again if they play like that.", "A storm in the dressing room. The board loves it.", new(Team: -4, Board: 3)),
        ]);

    private static PressQuestion Unhappy(PressContext c, PressPlayer player) => new(
        PressTopic.UnhappyPlayer,
        $"Is {player.Name} unhappy with his role?",
        [
            new(PressTone.Protective, $"{player.Name} is a very important player for us.", $"{player.Name} reads it and feels wanted.", new(Player: 5)),
            new(PressTone.Critical, "Minutes are earned in training. Nobody is guaranteed anything.", $"Fair to the rest of the squad; {player.Name} takes it personally.", new(Team: 1, Player: -5)),
            new(PressTone.Deflect, "What happens in the dressing room stays there.", "Discreet.", new(Player: 1)),
        ])
    {
        Player = player.Id,
    };
}
