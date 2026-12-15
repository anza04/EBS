using Ebm.Domain.Chemistry;
using Ebm.Domain.Players;
using Ebm.Domain.Players.Ratings;
using Ebm.Domain.Tactics;

namespace Ebm.Domain.Matches.Simulation;

public sealed partial class MatchSimulation
{
    /// <summary>Lowest energy a player starts with, whatever his fitness.</summary>
    private const double MinStartEnergy = 40;

    private static readonly Position[] Slots = Enum.GetValues<Position>();

    /// <summary>A player in the match: his line, ratings, assignment and form of the day.</summary>
    private sealed class Runner
    {
        private readonly int[] _ratings;

        public Runner(SheetPlayer sheet, PlayerEvaluation evaluation, TacticalAssignment assignment, double form, double playerForm)
        {
            Player = sheet.Player;
            Priority = sheet.Priority;
            Assignment = assignment;
            Form = form;
            PlayerForm = Math.Clamp(playerForm, -Players.PlayerForm.MaxTotal, Players.PlayerForm.MaxTotal);
            A = Players.PlayerForm.Apply(Player.Attributes, PlayerForm);
            var shift = (int)Math.Round(PlayerForm);
            _ratings = [.. Slots.Select(p => Math.Clamp(evaluation.At(p).EffectiveRating + shift, Player.MinRating, Player.MaxRating))];
            MaxEnergy = Math.Max(MinStartEnergy, Player.Fitness);
            Line = new PlayerLine(Player, sheet.StartingPosition) { Energy = MaxEnergy };
        }

        public Player Player { get; }

        /// <summary>The attributes he plays with today: his own, moved by <see cref="PlayerForm"/> (docs/MATCH_ENGINE.md §11).</summary>
        public PlayerAttributes A { get; }

        /// <summary>Season, streak and game form together, in attribute points.</summary>
        public double PlayerForm { get; }

        public PlayerTendencies T => Player.Tendencies;

        public string Name => Player.LastName;

        public PlayerLine Line { get; }

        public int Priority { get; }

        public TacticalAssignment Assignment { get; set; }

        /// <summary>Foul count at which the user kept him on court (decision points, §12.8); −1 when never.</summary>
        public int KeptAtFouls { get; set; } = -1;

        /// <summary>Kept in and told to play careful defense while at <see cref="KeptAtFouls"/>.</summary>
        public bool PlaysCareful { get; set; }

        /// <summary>Make-probability change of the day (random, wider for inconsistent players, plus morale).</summary>
        public double Form { get; }

        public double MaxEnergy { get; }

        public double Energy
        {
            get => Line.Energy;
            set => Line.Energy = Math.Clamp(value, 0, MaxEnergy);
        }

        public int Rating(Position position) => _ratings[(int)position];
    }

    /// <summary>A team's state: players, the five on court (one per slot, guards first), score, fouls and timeouts.</summary>
    private sealed class Team
    {
        public Team(TeamSide side, TeamSheet sheet, PlayerRatingCalculator calculator, Random random, DateOnly? date, bool usePlayerForm)
        {
            Side = side;
            Sheet = sheet;
            Tactics = sheet.Tactics;
            Runners =
            [
                .. sheet.Players.Select(p => new Runner(
                    p,
                    calculator.Evaluate(p.Player),
                    sheet.Tactics.AssignmentOf(p.Player),
                    (Normal(random) * (0.01 + (0.03 * (100 - p.Player.Attributes.Consistency) / 100.0))) + ChemistryModel.FormEdge(p.Player.Morale),
                    !usePlayerForm ? 0 : (date is { } day ? Players.PlayerForm.Trend(p.Player, day) : 0) + Players.PlayerForm.Game(p.Player, random))),
            ];
            foreach (var runner in Runners.Where(r => r.Line.StartingPosition is not null))
            {
                Court[(int)runner.Line.StartingPosition!.Value] = runner;
                runner.Line.IsOnCourt = true;
            }
        }

        public TeamSide Side { get; }

        public TeamSheet Sheet { get; }

        public List<Runner> Runners { get; }

        public Runner?[] Court { get; } = new Runner?[5];

        public IEnumerable<Runner> OnCourt => Court.Where(r => r is not null)!;

        public TeamTactics Tactics { get; private set; }

        public bool Automatic { get; set; } = true;

        /// <summary>The engine's coach makes rotation substitutions even while the user manages the side.</summary>
        public bool AutoSubstitutions { get; set; }

        public int Score { get; set; }

        public int PeriodFouls { get; set; }

        public int TimeoutsLeft { get; set; }

        /// <summary>Points scored since the opponent last scored.</summary>
        public int Run { get; set; }

        /// <summary>Game seconds elapsed at this team's last timeout.</summary>
        public double LastTimeout { get; set; } = double.MinValue;

        /// <summary>The next possession starts with a play drawn up in the team's own timeout.</summary>
        public bool AfterTimeout { get; set; }

        /// <summary>A team talk can be given now (after the team's own timeout or between periods; §12.4).</summary>
        public bool TalkReady { get; set; }

        public TeamTalk? Talk { get; set; }

        /// <summary>The coach's game plan (§13) and the opponent it means to stop.</summary>
        public GamePlan Plan { get; set; } = GamePlan.None;

        public Runner? PlanStar { get; set; }

        /// <summary>Period in which the coach last argued with the referees (§14); 0 = never.</summary>
        public int ArguedPeriod { get; set; }

        /// <summary>Fired up by a bench technical until the team has played this many possessions.</summary>
        public int FiredUpUntil { get; set; }

        /// <summary>The referees lean this team's way until it has played this many possessions.</summary>
        public int MakeupUntil { get; set; }

        /// <summary>The opponent a <see cref="TeamTalk.LockDown"/> talk targets.</summary>
        public Runner? TalkTarget { get; set; }

        /// <summary>How well the players took the talk, 0.3–1.5.</summary>
        public double TalkPower { get; set; }

        /// <summary>The talk lasts until the team has played this many possessions.</summary>
        public int TalkUntil { get; set; }

        public bool Talking(TeamTalk talk) => Talk == talk && Possessions < TalkUntil;

        /// <summary>The user's clutch-time call (§12.2): go-to player and play.</summary>
        public Runner? ClutchPlayer { get; set; }

        public ClutchPlay ClutchCall { get; set; }

        /// <summary>Opponent possession count up to which a surprise change of defense still bites (§12.8).</summary>
        public int SurpriseUntil { get; set; } = -1;

        /// <summary>Points from field goals, and those at the rim or in the post: what the opposing coach reads.</summary>
        public int FieldGoalPoints { get; set; }

        public int InsidePoints { get; set; }

        public int Possessions { get; set; }

        /// <summary>Period whose closing minutes the coach already reviewed.</summary>
        public int ClosingReviewed { get; set; }

        public int[] TurnoverCauses { get; } = new int[Enum.GetValues<TurnoverCause>().Length];

        public int FastBreakPossessions { get; set; }

        public int SecondaryPossessions { get; set; }

        public int FastBreakPoints { get; set; }

        public int SecondChancePoints { get; set; }

        public int PassedUp { get; set; }

        public double MeanSpeed => OnCourt.Select(r => (double)r.A.Speed).DefaultIfEmpty(50).Average();

        public TeamAnalytics Analytics() => new(
            Enum.GetValues<TurnoverCause>().ToDictionary(c => c, c => TurnoverCauses[(int)c]),
            Runners.Sum(r => r.Line.Steals),
            FastBreakPossessions,
            SecondaryPossessions,
            FastBreakPoints,
            SecondChancePoints,
            PassedUp);

        /// <summary>Situational plays run, by description (summarised in the tactical notes).</summary>
        public SortedDictionary<string, int> Situations { get; } = new(StringComparer.Ordinal);

        public int ThreeMade => Runners.Sum(r => r.Line.ThreePointMade);

        public int ThreeAttempted => Runners.Sum(r => r.Line.ThreePointAttempted);

        public int Turnovers => Runners.Sum(r => r.Line.Turnovers);

        public Runner? Find(PlayerId id) => Runners.FirstOrDefault(r => r.Player.Id == id);

        public void SetTactics(TeamTactics tactics)
        {
            Tactics = tactics;
            foreach (var runner in Runners)
            {
                runner.Assignment = tactics.AssignmentOf(runner.Player);
            }
        }

        public int SlotOf(Runner runner) => Array.IndexOf(Court, runner);
    }

    private static double Normal(Random random)
    {
        // Box–Muller.
        var u1 = 1.0 - random.NextDouble();
        var u2 = random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
