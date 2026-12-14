using Ebm.Domain.Common;
using Ebm.Domain.Players;

namespace Ebm.Domain.Matches.Simulation;

/// <summary>
/// Match drama (docs/MATCH_ENGINE.md §12): momentum and the crowd, clutch time and the user's clutch call, hot and
/// cold shooters, team talks and the storyline commentary. Commentary wording draws on its own random generator, so
/// it never changes what happens on court.
/// </summary>
public sealed partial class MatchSimulation
{
    /// <summary>Field goals in a row that make a shooter hot.</summary>
    public const int HotStreak = 3;

    /// <summary>Misses in a row that make a shooter cold.</summary>
    public const int ColdStreak = 4;

    /// <summary>Clutch time: the last two minutes of the fourth quarter or an overtime, margin within five.</summary>
    public const int ClutchSeconds = 120;

    /// <summary>Own possessions a team talk lasts.</summary>
    public const int TalkPossessions = 8;

    private readonly Random _voice;
    private double _momentum;
    private bool _crowdOnFire;
    private double _lastScore;
    private bool _quietNoted;
    private bool _clutchAnnounced;
    private int _lastLeader;

    /// <summary>−1 … +1: who has the momentum (positive = home). Scoring swings it, every possession fades it, a timeout breaks it.</summary>
    public double Momentum => _momentum;

    /// <summary>A home run of ten unanswered points has set the crowd off (until the visitors score or call a timeout).</summary>
    public bool CrowdOnFire => _crowdOnFire;

    public bool IsClutchTime => !IsFinished && Period >= _rules.Periods && SecondsLeft <= ClutchSeconds && Math.Abs(_home.Score - _away.Score) <= 5;

    /// <summary>Live mode: the side may give a team talk now (after its own timeout or between periods).</summary>
    public bool CanGiveTeamTalk(TeamSide side) => Mode == SimulationMode.Live && !IsFinished && Get(side).TalkReady;

    /// <summary>The side's team talk still in effect, if any.</summary>
    public TeamTalk? ActiveTalk(TeamSide side)
    {
        var team = Get(side);
        return team.Talk is { } talk && team.Talking(talk) ? talk : null;
    }

    public (PlayerId? Player, ClutchPlay Play) ClutchCall(TeamSide side) => (Get(side).ClutchPlayer?.Player.Id, Get(side).ClutchCall);

    /// <summary>Live mode: the go-to player and the play a managed side runs in clutch time.</summary>
    public void SetClutchCall(TeamSide side, PlayerId? player, ClutchPlay play)
    {
        RequireLive();
        RequireRunning();
        var team = Get(side);
        team.ClutchPlayer = player is { } id ? team.Find(id) ?? throw new DomainValidationException("That player is not in the squad.") : null;
        team.ClutchCall = Guard.Defined(play, "Clutch play");
    }

    /// <summary>Live mode: a team talk after the side's own timeout or between periods; <paramref name="target"/> is the opponent to lock down.</summary>
    public void GiveTeamTalk(TeamSide side, TeamTalk talk, PlayerId? target = null)
    {
        RequireLive();
        RequireRunning();
        Guard.Defined(talk, "Team talk");
        var team = Get(side);
        if (!team.TalkReady)
        {
            throw new DomainValidationException("Team talks are given in your own timeouts or between periods.");
        }

        Runner? opponent = null;
        if (talk == TeamTalk.LockDown)
        {
            opponent = (target is { } id ? Get(side.Other()).Find(id) : null) ?? throw new DomainValidationException("Choose the opponent to lock down.");
        }

        ApplyTalk(team, talk, opponent);
    }

    // ---------------------------------------------------------------- team talks

    private void ApplyTalk(Team team, TeamTalk talk, Runner? target)
    {
        var margin = team.Score - Get(team.Side.Other()).Score;
        var court = team.OnCourt.ToList() is { Count: > 0 } c ? c : team.Runners;
        var power = 0.4 + (0.8 * court.Average(r => (r.A.Leadership + r.A.Concentration) / 2.0) / 100.0);
        power *= talk switch
        {
            TeamTalk.PushPace => margin < 0 ? 1.15 : margin >= 10 ? 0.7 : 1,
            TeamTalk.LockDown => court.Average(DefenseRating) / 60.0,
            TeamTalk.StayCalm => margin >= -5 ? 1.15 : margin <= -10 ? 0.6 : 0.9,
            _ => margin <= -6 ? 1.3 : margin >= 6 ? 0.5 : 1,
        };
        team.Talk = talk;
        team.TalkTarget = target;
        team.TalkPower = Math.Clamp(power, 0.3, 1.5);
        team.TalkUntil = team.Possessions + TalkPossessions;
        team.TalkReady = false;
        if (talk == TeamTalk.StayCalm)
        {
            foreach (var r in team.Runners.Where(r => r.Line.Streak < 0))
            {
                r.Line.Streak = 0;
            }
        }

        var what = talk switch
        {
            TeamTalk.PushPace => "push the pace",
            TeamTalk.LockDown => $"lock down {target!.Name}",
            TeamTalk.StayCalm => "stay calm",
            _ => "get angry",
        };
        var reaction = team.TalkPower >= 1.05 ? "the players are fired up" : team.TalkPower < 0.7 ? "the message falls flat" : "the players listen";
        Note(team, $"Team talk: {what} ({reaction}).");
        Emit(MatchEventKind.Highlight, team.Side, null, target?.Player.Id, 0, $"{team.Sheet.Name} team talk: {what}. {char.ToUpperInvariant(reaction[0])}{reaction[1..]}.");
    }

    /// <summary>The engine's coach picks a talk in its own timeouts: stop a hot shooter, else fight back, else calm down.</summary>
    private void AutoTalk(Team team)
    {
        var opp = Get(team.Side.Other());
        var hot = opp.OnCourt.Where(r => r.Line.IsHot).MaxBy(r => r.Line.Points);
        var margin = team.Score - opp.Score;
        var talk = hot is not null ? TeamTalk.LockDown : margin <= -6 ? TeamTalk.GetAngry : margin >= 0 ? TeamTalk.StayCalm : TeamTalk.PushPace;
        ApplyTalk(team, talk, hot);
    }

    private static double TalkTurnovers(Team off, Team def) =>
        (off.Talking(TeamTalk.StayCalm) ? 1 - (0.25 * off.TalkPower) : 1) * (def.Talking(TeamTalk.GetAngry) ? 1 + (0.25 * def.TalkPower) : 1);

    private static double TalkPace(Team off) => off.Talking(TeamTalk.PushPace) ? 1 - (0.15 * off.TalkPower) : 1;

    private static double TalkFastBreak(Team running) => running.Talking(TeamTalk.PushPace) ? 0.08 * running.TalkPower : 0;

    private static double TalkFouls(Team def) => def.Talking(TeamTalk.GetAngry) ? 1 + (0.2 * def.TalkPower) : 1;

    // ---------------------------------------------------------------- momentum, streaks, clutch

    private double MomentumFor(Team team) => team.Side == TeamSide.Home ? _momentum : -_momentum;

    /// <summary>Make-chance change from momentum, the crowd, the shooter's streak and team talks.</summary>
    private double DramaEdge(Team off, Team def, Runner shooter)
    {
        var p = (0.03 * MomentumFor(off)) + SurpriseEdge(off, def);
        p += _crowdOnFire && off.Side == TeamSide.Home ? 0.015 : 0;
        p += shooter.Line.IsHot ? 0.03 : shooter.Line.IsCold ? -0.02 : 0;
        p -= off.Talking(TeamTalk.PushPace) ? 0.005 * off.TalkPower : 0;
        p += off.Talking(TeamTalk.GetAngry) ? 0.01 * off.TalkPower : 0;
        p += off.Talking(TeamTalk.StayCalm) && IsClutch() ? 0.01 * off.TalkPower : 0;
        if (def.Talking(TeamTalk.LockDown))
        {
            p += def.TalkTarget == shooter ? -0.05 * def.TalkPower : 0.01;
        }

        return p;
    }

    /// <summary>Shot share: hot shooters want the ball, cold ones hide, a locked-down player can't get free.</summary>
    private static double DramaUsage(Team def, Runner r) =>
        (r.Line.IsHot ? 1.3 : r.Line.IsCold ? 0.8 : 1)
        * (def.Talking(TeamTalk.LockDown) && def.TalkTarget == r ? Math.Max(0.3, 1 - (0.4 * def.TalkPower)) : 1);

    /// <summary>The user's clutch call applies to a managed side's half-court possessions in clutch time.</summary>
    private ClutchPlay? ClutchCallFor(Team off, bool fastBreak) =>
        !fastBreak && !off.Automatic && IsClutchTime && (off.ClutchPlayer is not null || off.ClutchCall != ClutchPlay.Auto) ? off.ClutchCall : null;

    private static double IsolationEdge(Runner r) => 0.0005 * (r.A.BallHandling + r.T.Isolation - 120);

    private void Swing(Team scorer, int points)
    {
        _momentum = Math.Clamp(_momentum + ((scorer.Side == TeamSide.Home ? 1 : -1) * 0.06 * points), -1, 1);
        _lastScore = _elapsed;
        _quietNoted = false;
        if (scorer.Side == TeamSide.Away)
        {
            _crowdOnFire = false;
        }
    }

    /// <summary>A timeout breaks the opponent's momentum and quiets the crowd when the visitors call it.</summary>
    private void BreakMomentum(Team team)
    {
        team.TalkReady = true;
        if (MomentumFor(team) < 0)
        {
            _momentum *= 0.4;
        }

        if (team.Side == TeamSide.Away)
        {
            _crowdOnFire = false;
        }
    }

    private void BeforePossession()
    {
        _home.TalkReady = _away.TalkReady = false;
        _momentum *= 0.93;
        if (!_quietNoted && _possessions > 0 && _elapsed - _lastScore >= 120)
        {
            _quietNoted = true;
            Emit(MatchEventKind.Highlight, null, null, null, 0, "Neither side has scored for two minutes.");
        }

        if (!_clutchAnnounced && IsClutchTime)
        {
            _clutchAnnounced = true;
            var margin = _home.Score - _away.Score;
            var state = margin == 0 ? $"tied at {_home.Score}" : $"{(margin > 0 ? _home : _away).Sheet.Name} up {Math.Abs(margin)}";
            Emit(MatchEventKind.Highlight, null, null, null, 0, $"Clutch time: {state} with {SecondsLeft / 60}:{SecondsLeft % 60:00} to play.");
            if (Setup.Stakes.Count > 1)
            {
                Emit(MatchEventKind.Highlight, null, null, null, 0, Setup.Stakes[1].Reminder);
            }
        }
    }

    private void AfterPeriod()
    {
        if (!IsFinished)
        {
            _home.TalkReady = _away.TalkReady = true;
            _momentum *= 0.5;
        }
    }

    /// <summary>Updates a shooter's streak and calls out hot and cold shooters.</summary>
    private void Streak(Team off, Runner shooter, bool made)
    {
        var line = shooter.Line;
        line.Streak = made ? Math.Max(line.Streak, 0) + 1 : Math.Min(line.Streak, 0) - 1;
        var text = line.Streak switch
        {
            HotStreak => $"{shooter.Name} is heating up: {HotStreak} straight field goals.",
            5 => $"{shooter.Name} is on fire: five in a row!",
            -ColdStreak => $"{shooter.Name} has gone cold: {ColdStreak} straight misses.",
            _ => null,
        };
        if (text is not null)
        {
            Emit(MatchEventKind.Highlight, off.Side, shooter.Player.Id, null, 0, text);
        }
    }

    /// <summary>Storylines after points: milestones, runs and the crowd, lead changes and ties.</summary>
    private void React(Team team, Runner scorer, int points)
    {
        var before = scorer.Line.Points - points;
        foreach (var mark in (int[])[20, 30, 40])
        {
            if (before < mark && scorer.Line.Points >= mark)
            {
                Emit(MatchEventKind.Highlight, team.Side, scorer.Player.Id, null, 0, $"{scorer.Name} reaches {mark} points.");
            }
        }

        if (team.Run >= 10 && team.Run - points < 10)
        {
            var name = team.Sheet.Name;
            string text;
            if (_neutral)
            {
                text = $"{name} are on a {team.Run}–0 run.";
            }
            else if (team.Side == TeamSide.Home)
            {
                _crowdOnFire = true;
                text = $"The crowd is on fire! A {team.Run}–0 run for {name}.";
            }
            else
            {
                text = $"{name} silence the crowd with a {team.Run}–0 run.";
            }

            Emit(MatchEventKind.Highlight, team.Side, null, null, 0, text);
        }

        var lead = Math.Sign(_home.Score - _away.Score);
        if (Period >= 2 && lead != 0 && _lastLeader != 0 && lead != _lastLeader)
        {
            Emit(MatchEventKind.Highlight, team.Side, null, null, 0, $"{team.Sheet.Name} take the lead, {_home.Score}–{_away.Score}.");
        }
        else if (Period >= _rules.Periods && lead == 0)
        {
            Emit(MatchEventKind.Highlight, null, null, null, 0, $"All square at {_home.Score}–{_away.Score}.");
        }

        _lastLeader = lead != 0 ? lead : _lastLeader;
    }

    // ---------------------------------------------------------------- commentary wording

    private string Say(params string[] options) => options[_voice.Next(options.Length)];

    private string MadeText(Runner shooter, Runner? passer, string what, ShotType type, bool andOne, bool answered)
    {
        var s = shooter.Name;
        var verb = what == "with a dunk"
            ? Say("slams it home", "throws it down", "hammers it home")
            : type == ShotType.Three
                ? Say("scores", "drains it", "buries a three", "knocks it down")
                : Say("scores", "finishes", "converts", "gets the basket");
        return $"{s} {verb} {what}"
            + (passer is null ? string.Empty : Say($" (assist {passer.Name})", $", fed by {passer.Name}", $" off a feed from {passer.Name}"))
            + (answered ? ", bouncing back from earlier misses" : string.Empty)
            + (andOne ? ", and one!" : ".")
            + ClutchFlavour(shooter, type);
    }

    /// <summary>Clutch time: a basket that ties the game or puts the shooter's side ahead gets a call (the points are already on the board).</summary>
    private string ClutchFlavour(Runner shooter, ShotType type)
    {
        if (!IsClutchTime)
        {
            return string.Empty;
        }

        var side = _home.Runners.Contains(shooter) ? _home : _away;
        var margin = side.Score - Get(side.Side.Other()).Score;
        var points = type == ShotType.Three ? 3 : 2;
        return margin >= 0 && margin - points <= 0
            ? Say(" Huge basket!", " What a shot in crunch time!", " Ice in the veins!")
            : string.Empty;
    }

    private string MissedText(Runner shooter, string what, ShotType type) =>
        $"{shooter.Name} {(type == ShotType.Three ? Say("misses", "can't find the range", "rims out", "is off target") : Say("misses", "can't convert", "comes up empty", "is off target"))} {what}.";
}
