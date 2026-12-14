namespace Ebm.Domain.Matches.Simulation;

/// <summary>What the coach tells his players in a timeout or between periods (docs/MATCH_ENGINE.md §12.4).</summary>
public enum TeamTalk
{
    /// <summary>Run: shorter possessions and more fast breaks, a few rushed shots.</summary>
    PushPace,

    /// <summary>Shut down one opponent: he shoots less and worse, his teammates get a little more room.</summary>
    LockDown,

    /// <summary>Fewer turnovers, cold shooters reset, steadier in the clutch.</summary>
    StayCalm,

    /// <summary>More pressure and fouls, a little extra fight; best when trailing.</summary>
    GetAngry,
}

/// <summary>The play a managed side runs in clutch time (docs/MATCH_ENGINE.md §12.2).</summary>
public enum ClutchPlay
{
    /// <summary>The usual offense, with the go-to player (if any) taking the shot.</summary>
    Auto,

    Isolation,

    PickAndRoll,

    CornerThree,

    /// <summary>Attack the rim hunting the foul: a drive with far more shooting fouls drawn.</summary>
    DrawFoul,
}
