using Ebm.Domain.Players;

namespace Ebm.Domain.Matches.Simulation;

/// <summary>
/// Game plans (docs/MATCH_ENGINE.md §13) and referees (§14): the plan's points move shot selection, make chances,
/// rebounds and transition; the crew moves every foul chance, gives technical fouls and hears the coach argue. A neutral
/// crew and empty plans change nothing and draw no random numbers, so setups without them play exactly as before.
/// </summary>
public sealed partial class MatchSimulation
{
    /// <summary>Own possessions an argument with the referees lasts (fired up after a technical, or a make-up whistle).</summary>
    public const int ArguePossessions = 6;

    /// <summary>Technical foul chance per personal foul with an average crew.</summary>
    public const double TechnicalBase = 0.01;

    private RefereeCrew Crew => Setup.Referees;

    private bool HasCrew => Crew.Referees.Count > 0;

    public GamePlan Plan(TeamSide side) => Get(side).Plan;

    /// <summary>Live mode: the side's coach may argue a call now (once a period, with referees assigned).</summary>
    public bool CanArgue(TeamSide side) => Mode == SimulationMode.Live && !IsFinished && HasCrew && Get(side).ArguedPeriod != Period;

    /// <summary>
    /// Live mode: the coach argues with the referees. A short-tempered crew may call a technical (one free throw for the
    /// opponent, but the side is fired up for a few possessions); otherwise the referees listen and the next few calls
    /// lean the side's way. Returns whether a technical was called.
    /// </summary>
    public bool ArgueCall(TeamSide side)
    {
        RequireLive();
        RequireRunning();
        if (!CanArgue(side))
        {
            throw new Common.DomainValidationException("You can argue with the referees once a period.");
        }

        var team = Get(side);
        var opponent = Get(side.Other());
        team.ArguedPeriod = Period;
        if (_random.NextDouble() < 0.2 + (0.5 * Crew.Temper))
        {
            team.FiredUpUntil = team.Possessions + ArguePossessions;
            _momentum = Math.Clamp(_momentum + (side == TeamSide.Home ? 0.2 : -0.2), -1, 1);
            Note(team, "Technical foul on the bench after arguing a call: the players are fired up.");
            Emit(MatchEventKind.Highlight, side, null, null, 0, $"Technical foul on the {team.Sheet.Name} bench! The coach is furious, and his players feed off it.");
            TechnicalFreeThrow(opponent);
            return true;
        }

        team.MakeupUntil = team.Possessions + ArguePossessions;
        Note(team, "The coach argued a call; the referees listened.");
        Emit(MatchEventKind.Highlight, side, null, null, 0, $"The {team.Sheet.Name} coach has words with the referees. They hear him out.");
        return false;
    }

    private void SetPlans(MatchSetup setup)
    {
        _home.Plan = setup.HomePlan;
        _away.Plan = setup.AwayPlan;
        _home.PlanStar = setup.HomePlan.Star is { } h ? _away.Find(h) : null;
        _away.PlanStar = setup.AwayPlan.Star is { } a ? _home.Find(a) : null;
    }

    // ---------------------------------------------------------------- game plan effects

    private static double Power(Team team, GamePlanFocus focus) => team.Plan.Has(focus) ? team.Plan.Power : 0;

    /// <summary>The defense's plan on the offense's shot mix.</summary>
    private static double PlanShotMix(Team def, ShotType type)
    {
        var paint = Power(def, GamePlanFocus.ProtectPaint);
        var line = Power(def, GamePlanFocus.RunOffThreeLine);
        return type switch
        {
            ShotType.Rim or ShotType.Post => (1 - (0.15 * paint)) * (1 + (0.1 * line)),
            ShotType.Three => (1 + (0.12 * paint)) * (1 - (0.2 * line)),
            _ => 1 + (0.1 * line),
        };
    }

    /// <summary>Make-chance change from both plans and a bench fired up by a technical.</summary>
    private static double PlanEdge(Team off, Team def, Runner shooter, ShotType type)
    {
        var p = type switch
        {
            ShotType.Rim or ShotType.Post => -0.02 * Power(def, GamePlanFocus.ProtectPaint),
            ShotType.Three => -0.015 * Power(def, GamePlanFocus.RunOffThreeLine),
            _ => 0,
        };
        if (def.Plan.Has(GamePlanFocus.StopStar) && def.PlanStar is not null)
        {
            p += def.PlanStar == shooter ? -0.035 * def.Plan.Power : 0.006;
        }

        return p + (off.Possessions < off.FiredUpUntil ? 0.015 : 0);
    }

    /// <summary>The star the defense plans to stop gets fewer shots.</summary>
    private static double PlanUsage(Team def, Runner r) =>
        def.Plan.Has(GamePlanFocus.StopStar) && def.PlanStar == r ? Math.Max(0.5, 1 - (0.25 * def.Plan.Power)) : 1;

    private static double PlanOffensiveRebound(Team off) => 0.05 * Power(off, GamePlanFocus.CrashGlass);

    /// <summary>Fast breaks: pushing the pace runs more; a team that crashed the glass gets caught behind the play.</summary>
    private double PlanFastBreak(Team running) =>
        (0.08 * Power(running, GamePlanFocus.PushTransition)) + (0.05 * Power(Get(running.Side.Other()), GamePlanFocus.CrashGlass));

    private static double PlanPace(Team off) => 1 - (0.08 * Power(off, GamePlanFocus.PushTransition));

    private static double PlanTurnovers(Team off) => 1 + (0.05 * Power(off, GamePlanFocus.PushTransition));

    /// <summary>Halftime: the commentary says whether the plan to stop a star is working.</summary>
    private void PlanHalftime()
    {
        foreach (var team in new[] { _home, _away })
        {
            if (!team.Plan.Has(GamePlanFocus.StopStar) || team.PlanStar is not { } star)
            {
                continue;
            }

            var points = star.Line.Points;
            var text = points <= 6 ? $"{team.Sheet.Name}'s game plan is working: {star.Name} has only {points} points at the half."
                : points >= 14 ? $"{star.Name} is beating {team.Sheet.Name}'s game plan: {points} points at the half."
                : null;
            if (text is not null)
            {
                Emit(MatchEventKind.Highlight, team.Side, star.Player.Id, null, 0, text);
            }
        }
    }

    // ---------------------------------------------------------------- referees

    /// <summary>Foul-chance factor of the crew for the defending side, with a make-up whistle after the other coach argued.</summary>
    private double RefFouls(Team def)
    {
        if (!HasCrew)
        {
            return 1;
        }

        var side = _neutral ? 1 : def.Side == TeamSide.Away ? Crew.AwayFoulFactor : Crew.HomeFoulFactor;
        var makeup = Get(def.Side.Other()) is var other && other.Possessions < other.MakeupUntil ? 1.25 : 1;
        return Crew.FoulFactor * side * makeup;
    }

    /// <summary>
    /// After a personal foul: a technical for the fouler, more likely with a short-tempered crew, a player who loses
    /// concentration, a side trailing by ten or told to get angry.
    /// </summary>
    private bool Technical(Team team, Runner fouler)
    {
        if (!HasCrew || fouler.Line.PersonalFouls >= _rules.FoulOutLimit)
        {
            return false;
        }

        var trailing = Get(team.Side.Other()).Score - team.Score >= 10;
        var chance = TechnicalBase * Crew.TechnicalFactor
            * (fouler.A.Concentration < 50 ? 1.5 : 1)
            * (trailing ? 1.5 : 1)
            * (team.Talking(TeamTalk.GetAngry) ? 1.5 : 1);
        if (_random.NextDouble() >= chance)
        {
            return false;
        }

        fouler.Line.PersonalFouls++;
        Emit(MatchEventKind.Highlight, team.Side, fouler.Player.Id, null, 0, Say(
            $"Technical foul on {fouler.Name} for complaining! That's foul number {fouler.Line.PersonalFouls}.",
            $"{fouler.Name} lets the referee know what he thinks, and gets a technical ({fouler.Line.PersonalFouls} PF)."));
        return true;
    }

    /// <summary>One free throw for a technical, taken by the best free-throw shooter on court; play resumes as before.</summary>
    private void TechnicalFreeThrow(Team shooting)
    {
        if (IsFinished || shooting.OnCourt.MaxBy(r => r.A.FreeThrow) is not { } shooter)
        {
            return;
        }

        FreeThrows(shooting, shooter, 1);
    }
}
