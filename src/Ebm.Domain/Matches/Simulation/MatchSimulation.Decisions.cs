using Ebm.Domain.Common;
using Ebm.Domain.Players;
using Ebm.Domain.Tactics;

namespace Ebm.Domain.Matches.Simulation;

/// <summary>
/// Decision points (docs/MATCH_ENGINE.md §12.8): in live mode the managed side is asked what to do at key moments
/// (an opponent run, foul trouble, the last possession, late fouling). Each moment is asked once; the user answers
/// with <see cref="Decide"/> or lets it pass with <see cref="DismissDecision"/>. Nothing here draws on the match's
/// random generator, so asking never changes what happens on court.
/// </summary>
public sealed partial class MatchSimulation
{
    /// <summary>Unanswered opponent points that raise a run decision.</summary>
    public const int DecisionRun = 8;

    /// <summary>Opponent possessions a surprise change of defense keeps them off balance.</summary>
    public const int SurprisePossessions = 3;

    private readonly HashSet<string> _decided = new(StringComparer.Ordinal);

    /// <summary>The decision the managed side faces before the next possession, if any (live mode only).</summary>
    public MatchDecision? PendingDecision(TeamSide side)
    {
        if (Mode != SimulationMode.Live || IsFinished || !_periodRunning || Get(side).Automatic)
        {
            return null;
        }

        return Candidates(Get(side)).FirstOrDefault(d => !_decided.Contains(d.Key));
    }

    /// <summary>Answers the pending decision with one of its options.</summary>
    public void Decide(TeamSide side, DecisionChoice choice)
    {
        RequireLive();
        RequireRunning();
        var decision = PendingDecision(side) ?? throw new DomainValidationException("There is no decision to make.");
        if (decision.Options.All(o => o.Choice != choice))
        {
            throw new DomainValidationException("That is not one of the options.");
        }

        _decided.Add(decision.Key);
        Apply(Get(side), decision, choice);
    }

    /// <summary>Lets the pending decision pass without acting on it.</summary>
    public void DismissDecision(TeamSide side)
    {
        if (PendingDecision(side) is { } decision)
        {
            _decided.Add(decision.Key);
        }
    }

    private IEnumerable<MatchDecision> Candidates(Team team)
    {
        var opp = Get(team.Side.Other());
        var margin = team.Score - opp.Score;
        var late = Period >= _rules.Periods;
        var clock = $"{SecondsLeft / 60}:{SecondsLeft % 60:00}";
        var timeout = team.TimeoutsLeft > 0;

        if (late && _possession == team.Side && !_nextFastBreak && _clock <= _rules.ShotClock && margin is >= -3 and <= 0)
        {
            var iso = PlayFor(team, DecisionChoice.Isolation);
            var handler = PlayFor(team, DecisionChoice.PickAndRoll);
            var shooter = PlayFor(team, DecisionChoice.DriveAndKick);
            var driver = PlayFor(team, DecisionChoice.DrawFoul);
            var drawn = timeout ? "Drawn up in a timeout. " : string.Empty;
            var need = margin == 0 ? "a basket wins it" : margin == -3 ? "you need a three to tie" : $"down {-margin}";
            yield return new MatchDecision(
                DecisionKind.LastPossession,
                "Last possession",
                $"Your ball, {clock} left, {(margin == 0 ? $"tied at {team.Score}" : need)}. What's the play?",
                [
                    new(DecisionChoice.Isolation, $"Isolation for {iso!.Name}", $"{drawn}Clear out and let him go to work."),
                    new(DecisionChoice.PickAndRoll, $"Pick and roll with {handler!.Name}", $"{drawn}Force a switch, read the defense."),
                    new(DecisionChoice.DriveAndKick, $"Drive and kick to {shooter!.Name}", $"{drawn}Collapse the defense, corner three."),
                    new(DecisionChoice.DrawFoul, $"{driver!.Name} attacks the rim", $"{drawn}Hunt the foul and the free throws."),
                    new(DecisionChoice.PlayOn, "Play on", "No timeout, coach's choice of shot."),
                ])
            { Key = $"last:{_possessions}" };
        }

        if (late && _possession == opp.Side && margin == 3 && _clock <= 10)
        {
            var bonus = team.PeriodFouls >= _rules.BonusFouls;
            yield return new MatchDecision(
                DecisionKind.FoulUpThree,
                "Up three",
                $"Up three with {clock} left, their ball. Foul before they can shoot the tying three?",
                [
                    new(DecisionChoice.StartFouling, "Foul before the three", bonus ? "Two free throws at most, then their foul game." : "Not in the bonus yet: the foul only resets the clock."),
                    new(DecisionChoice.PlayStraight, "Defend the line", "Run them off the three-point line."),
                ])
            { Key = $"up3:{Period}" };
        }

        if (late && _possession == opp.Side && ((margin is <= -3 and >= -8 && _clock <= 60) || (margin is -1 or -2 && _clock <= _rules.ShotClock)))
        {
            yield return new MatchDecision(
                DecisionKind.FoulToStopClock,
                "Stop the clock?",
                $"Down {-margin} with {clock} left, their ball. Foul to stop the clock?",
                [
                    new(DecisionChoice.StartFouling, "Foul", "Send their worst free-throw shooter to the line."),
                    new(DecisionChoice.PlayStraight, "Play it straight", "Get a stop and keep your fouls."),
                ])
            { Key = $"foul:{Period}" };
        }

        foreach (var r in team.OnCourt.Where(r => DecisionFoulTrouble(r)).OrderByDescending(r => r.Line.PersonalFouls).ThenBy(r => r.Priority))
        {
            var bench = Bench(team).Any();
            var stake = r.Line.PersonalFouls >= _rules.FoulOutLimit - 1 ? "one more and he's gone" : "early foul trouble";
            List<DecisionOption> options = bench ? [new(DecisionChoice.SitPlayer, $"Sit {r.Name}", "Bring on the best bench option at his spot.")] : [];
            options.Add(new(DecisionChoice.KeepCareful, "Keep him in, play careful", "He stays on but backs off on defense."));
            options.Add(new(DecisionChoice.KeepPlaying, "Keep him in", "He plays his normal game."));
            yield return new MatchDecision(
                DecisionKind.FoulTrouble,
                "Foul trouble",
                $"{r.Player.FullName} picks up foul number {r.Line.PersonalFouls} with {clock} left in the {MatchEvent.PeriodName(Period)} — {stake}.",
                options,
                r.Player.Id)
            { Key = $"fouls:{r.Player.Id}:{r.Line.PersonalFouls}" };
        }

        if (opp.Run >= DecisionRun)
        {
            List<DecisionOption> options = timeout ? [new(DecisionChoice.Timeout, "Call a timeout", "Break their momentum and rest your five.")] : [];
            options.Add(new(DecisionChoice.ChangeDefense, $"Switch to {PlayerCatalog.DisplayName(SurpriseDefense(team.Tactics.DefensiveSystem))}", "Surprise them: a few possessions before they adjust."));
            options.Add(new(DecisionChoice.LetItRide, "Let it ride", "Trust your leaders and keep the timeout."));
            yield return new MatchDecision(
                DecisionKind.OpponentRun,
                "They're on a run",
                $"{opp.Sheet.Name} are on a {opp.Run}–0 run ({_home.Score}–{_away.Score}, {clock} {MatchEvent.PeriodName(Period)}).",
                options)
            { Key = $"run:{opp.Score - opp.Run}" };
        }
    }

    /// <summary>Q1–Q3: as many fouls as the period number plus one; Q4 and overtimes: one away from fouling out.</summary>
    private bool DecisionFoulTrouble(Runner r) =>
        Period < _rules.Periods ? r.Line.PersonalFouls >= Period + 1 && r.Line.PersonalFouls < _rules.FoulOutLimit : r.Line.PersonalFouls == _rules.FoulOutLimit - 1;

    private static DefensiveSystem SurpriseDefense(DefensiveSystem current) =>
        TacticalModel.IsManBased(current) ? DefensiveSystem.Zone23 : DefensiveSystem.ManToMan;

    private void Apply(Team team, MatchDecision decision, DecisionChoice choice)
    {
        var opp = Get(team.Side.Other());
        string text;
        switch (choice)
        {
            case DecisionChoice.Timeout:
                Timeout(team);
                text = "timeout to stop the run";
                break;
            case DecisionChoice.ChangeDefense:
                var defense = SurpriseDefense(team.Tactics.DefensiveSystem);
                team.SetTactics(team.Tactics with { DefensiveSystem = defense });
                team.SurpriseUntil = opp.Possessions + SurprisePossessions;
                text = $"a surprise switch to {PlayerCatalog.DisplayName(defense)}";
                break;
            case DecisionChoice.LetItRide:
                var court = team.OnCourt.ToList();
                var leaders = court.Count == 0 ? 50 : court.Average(r => (r.A.Leadership + r.A.Concentration) / 2.0);
                if (leaders >= 60)
                {
                    _momentum *= 0.5;
                    text = "no timeout: the veterans steady the ship";
                }
                else
                {
                    text = "no timeout: the players look rattled";
                }

                break;
            case DecisionChoice.SitPlayer:
            case DecisionChoice.KeepCareful:
            case DecisionChoice.KeepPlaying:
                var player = team.Find(decision.Player!.Value)!;
                if (choice == DecisionChoice.SitPlayer)
                {
                    var slot = team.SlotOf(player);
                    var replacement = Bench(team).MaxBy(r => Value(team, r, slot))!;
                    Swap(team, slot, replacement);
                    text = $"{player.Name} sits with {player.Line.PersonalFouls} fouls, {replacement.Name} comes in";
                }
                else
                {
                    player.KeptAtFouls = player.Line.PersonalFouls;
                    player.PlaysCareful = choice == DecisionChoice.KeepCareful;
                    text = $"{player.Name} stays in with {player.Line.PersonalFouls} fouls{(player.PlaysCareful ? ", told to play careful" : string.Empty)}";
                }

                break;
            case DecisionChoice.PlayOn:
                text = "play on, no timeout";
                break;
            case DecisionChoice.StartFouling:
            case DecisionChoice.PlayStraight:
                var foul = choice == DecisionChoice.StartFouling;
                var s = team.Tactics.Situations;
                team.SetTactics(team.Tactics with
                {
                    Situations = decision.Kind == DecisionKind.FoulUpThree ? s with { FoulUpThree = foul } : s with { FoulWhenTrailing = foul },
                });
                text = foul ? "foul on purpose" : decision.Kind == DecisionKind.FoulUpThree ? "defend the three-point line" : "play it straight on defense";
                break;
            default:
                team.ClutchPlayer = PlayFor(team, choice);
                team.ClutchCall = choice switch
                {
                    DecisionChoice.Isolation => ClutchPlay.Isolation,
                    DecisionChoice.PickAndRoll => ClutchPlay.PickAndRoll,
                    DecisionChoice.DriveAndKick => ClutchPlay.CornerThree,
                    _ => ClutchPlay.DrawFoul,
                };
                if (team.TimeoutsLeft > 0)
                {
                    Timeout(team);
                }

                text = decision.Options.First(o => o.Choice == choice).Label;
                break;
        }

        Note(team, $"Coach's decision: {text}.");
        Emit(MatchEventKind.Highlight, team.Side, decision.Player, null, 0, $"{team.Sheet.Name} coach's call: {text}.");
    }

    /// <summary>The player a last-possession play goes to: the go-to player if one is set, else the best fit on court.</summary>
    private static Runner? PlayFor(Team team, DecisionChoice choice)
    {
        if (team.ClutchPlayer is { Line.IsOnCourt: true } go)
        {
            return go;
        }

        var court = team.OnCourt.ToList();
        return choice switch
        {
            DecisionChoice.Isolation => court.MaxBy(r => r.A.BallHandling + r.T.Isolation + r.A.MidRange + r.A.ThreePoint),
            DecisionChoice.PickAndRoll => court.MaxBy(r => r.A.BallHandling + r.A.Passing),
            DecisionChoice.DriveAndKick => court.MaxBy(r => r.A.ThreePoint),
            _ => court.MaxBy(r => FoulDrawing(r, ShotType.Rim) * r.A.FreeThrow),
        };
    }

    /// <summary>Make-chance change for a side caught by the opponent's surprise change of defense.</summary>
    private static double SurpriseEdge(Team off, Team def) => off.Possessions <= def.SurpriseUntil ? -0.025 : 0;

    /// <summary>The user kept a player in at his current foul count: the coach does not sit him for fouls.</summary>
    private static bool KeptIn(Runner r) => r.KeptAtFouls == r.Line.PersonalFouls;
}
