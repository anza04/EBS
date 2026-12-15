using Ebm.Domain.Players;

namespace Ebm.Domain.Office;

/// <summary>What the manager says in a one-on-one talk (docs/OFFICE.md §5).</summary>
public enum TalkKind
{
    /// <summary>Praise his recent form: works when he is playing well.</summary>
    Praise,

    /// <summary>Reassure him about his place: works when he is low.</summary>
    Reassure,

    /// <summary>Demand more: hard workers take up the challenge, others sulk.</summary>
    Demand,

    /// <summary>Promise him more minutes: a big lift now, reviewed after four weeks.</summary>
    PromiseMinutes,
}

/// <summary>The player as the talk sees him.</summary>
/// <param name="Form">Season and streak form in attribute points (<see cref="PlayerForm.Trend"/>).</param>
/// <param name="RecentMinutes">Minutes per club game over the last four weeks, if judged.</param>
/// <param name="BrokenPromises">Talk promises the manager has broken at this club: each makes the next one less believable.</param>
public sealed record TalkContext(string Name, int Morale, double Form, int WorkRate, int ExpectedMinutes, double? RecentMinutes, int BrokenPromises);

/// <summary>How the player took it.</summary>
public sealed record TalkOutcome(int MoraleChange, string Reply);

/// <summary>One-on-one talks and their promises (docs/OFFICE.md §5). Pure.</summary>
public static class TalkRules
{
    /// <summary>Days before the manager can talk to the same player again.</summary>
    public const int CooldownDays = 14;

    /// <summary>Days until a promise of minutes is reviewed.</summary>
    public const int PromiseDays = 28;

    /// <summary>Share of the promised minutes he must get for the promise to be kept.</summary>
    public const double KeptShare = 0.85;

    public const int KeptMorale = 3;

    public const int BrokenMorale = -10;

    /// <summary>A broken promise also costs the squad this much morale: the dressing room notices.</summary>
    public const int BrokenTeamMorale = -1;

    /// <summary>The fewest extra minutes worth promising over what he plays now.</summary>
    public const int MinExtraMinutes = 4;

    /// <summary>What can be promised: a few more minutes than now, up to 32.</summary>
    public static IReadOnlyList<int> PromiseChoices(TalkContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var now = (int)Math.Round(c.RecentMinutes ?? 0);
        return [.. new[] { 12, 18, 24, 28, 32 }.Where(m => m >= now + MinExtraMinutes)];
    }

    public static TalkOutcome Talk(TalkKind kind, TalkContext c, int? promisedMinutes = null)
    {
        ArgumentNullException.ThrowIfNull(c);
        return kind switch
        {
            TalkKind.Praise => c.Form >= 0
                ? new(4, $"{c.Name}: \"Thanks, coach. I feel good right now.\"")
                : c.Form > -2 ? new(1, $"{c.Name}: \"I know I can play better, but thanks.\"")
                : new(-1, $"{c.Name} looks puzzled: \"Praise? I'm playing terribly.\""),
            TalkKind.Reassure => c.Morale < 45
                ? new(5, $"{c.Name}: \"That means a lot. I needed to hear it.\"")
                : new(1, $"{c.Name} shrugs: \"I wasn't worried, coach.\""),
            TalkKind.Demand => c.WorkRate >= 65
                ? new(2, $"{c.Name}: \"Fair enough. You'll see the difference.\"")
                : c.WorkRate < 45 ? new(-6, $"{c.Name} storms out: \"Maybe look at the others first.\"")
                : new(-2, $"{c.Name} nods without a word. He didn't like it."),
            _ => Promise(c, promisedMinutes ?? throw new Common.DomainValidationException("Choose the minutes to promise.")),
        };
    }

    /// <summary>A promise lifts morale less with every promise broken before (at most four count).</summary>
    private static TalkOutcome Promise(TalkContext c, int minutes)
    {
        if (!PromiseChoices(c).Contains(minutes))
        {
            throw new Common.DomainValidationException($"Promise at least {MinExtraMinutes} minutes more than he plays now.");
        }

        var credibility = 1 - (0.25 * Math.Min(c.BrokenPromises, 3));
        var change = (int)Math.Round((c.Morale < 50 ? 9 : 6) * credibility);
        return new(change, c.BrokenPromises == 0
            ? $"{c.Name}: \"{minutes} minutes a game? Then I'm all in.\""
            : $"{c.Name}: \"I've heard promises before, coach. We'll see.\"");
    }

    /// <summary>Whether a promise was kept: minutes per club game since it was made against the promise.</summary>
    public static bool Kept(int promisedMinutes, double minutesPerGame) => minutesPerGame >= promisedMinutes * KeptShare;

    public static bool CanTalk(DateOnly? lastTalk, DateOnly today) => lastTalk is not { } last || today.DayNumber - last.DayNumber >= CooldownDays;
}
