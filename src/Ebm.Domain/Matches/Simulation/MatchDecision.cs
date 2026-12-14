using Ebm.Domain.Players;

namespace Ebm.Domain.Matches.Simulation;

/// <summary>A key moment in which the engine stops and asks the managing user what to do (docs/MATCH_ENGINE.md §12.8).</summary>
public enum DecisionKind
{
    /// <summary>The opponent is on a run of eight unanswered points or more.</summary>
    OpponentRun,

    /// <summary>A player on court has just picked up a foul that puts him in trouble.</summary>
    FoulTrouble,

    /// <summary>Last possession, trailing by up to three or tied: call the play.</summary>
    LastPossession,

    /// <summary>Trailing late on defense: foul to stop the clock or play it straight.</summary>
    FoulToStopClock,

    /// <summary>Up three in the last seconds on defense: foul before the tying three or defend the line.</summary>
    FoulUpThree,
}

/// <summary>An answer to a <see cref="MatchDecision"/>.</summary>
public enum DecisionChoice
{
    Timeout,
    ChangeDefense,
    LetItRide,
    SitPlayer,
    KeepCareful,
    KeepPlaying,
    Isolation,
    PickAndRoll,
    DriveAndKick,
    DrawFoul,
    PlayOn,
    StartFouling,
    PlayStraight,
}

public sealed record DecisionOption(DecisionChoice Choice, string Label, string Detail);

/// <summary>A pending decision for the managed side; <see cref="Player"/> is the player it concerns, if any.</summary>
public sealed record MatchDecision(DecisionKind Kind, string Title, string Prompt, IReadOnlyList<DecisionOption> Options, PlayerId? Player = null)
{
    internal string Key { get; init; } = string.Empty;
}
