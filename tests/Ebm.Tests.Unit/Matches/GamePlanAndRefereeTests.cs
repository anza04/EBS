using Ebm.Domain.Common;
using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;

namespace Ebm.Tests.Unit.Matches;

/// <summary>Game plans (docs/MATCH_ENGINE.md §13) and referees (§14) in the match engine.</summary>
public sealed class GamePlanAndRefereeTests
{
    private const int Games = 120;

    private static MatchSetup Setup(int seed) =>
        new(SimulationTeams.Team("Home", 60, seed), SimulationTeams.Team("Away", 60, seed + 7), seed) { UsePlayerForm = false };

    private static RefereeCrew Crew(double strictness, double bias = 0, double temper = 0.3) =>
        new([new Referee("A. One", "ITA", strictness, bias, temper), new Referee("B. Two", "ITA", strictness, bias, temper), new Referee("C. Three", "ITA", strictness, bias, temper)]);

    /// <summary>The away side's best-rated player: the star the home plan targets.</summary>
    private static PlayerId AwayStar(MatchSetup setup) => setup.Away.Players.OrderBy(p => p.Priority).First().Player.Id;

    [Fact]
    public void Empty_plans_and_no_referees_play_exactly_as_before()
    {
        var plain = new MatchSimulation(Setup(11)).RunToEnd();
        var explicitNone = new MatchSimulation(Setup(11) with { HomePlan = GamePlan.None, AwayPlan = GamePlan.None, Referees = RefereeCrew.Neutral }).RunToEnd();
        Assert.Equal((plain.HomeScore, plain.AwayScore, plain.Possessions), (explicitNone.HomeScore, explicitNone.AwayScore, explicitNone.Possessions));
    }

    [Fact]
    public void Stopping_the_star_cuts_his_scoring()
    {
        double free = 0, stopped = 0;
        for (var seed = 1; seed <= Games; seed++)
        {
            var setup = Setup(seed);
            var star = AwayStar(setup);
            free += new MatchSimulation(setup).RunToEnd().Lines(TeamSide.Away).Single(l => l.Player.Id == star).Points;
            var plan = new GamePlan([GamePlanFocus.StopStar], star);
            stopped += new MatchSimulation(setup with { HomePlan = plan }).RunToEnd().Lines(TeamSide.Away).Single(l => l.Player.Id == star).Points;
        }

        Assert.True(stopped < free * 0.9, $"Star scored {stopped / Games:0.0} with the plan, {free / Games:0.0} without.");
    }

    [Fact]
    public void Running_them_off_the_line_cuts_their_threes_and_packing_the_paint_adds_some()
    {
        int baseline = 0, offLine = 0, paint = 0;
        for (var seed = 1; seed <= Games; seed++)
        {
            var setup = Setup(seed);
            int Threes(GamePlan plan) => new MatchSimulation(setup with { HomePlan = plan }).RunToEnd().Lines(TeamSide.Away).Sum(l => l.ThreePointAttempted);
            baseline += Threes(GamePlan.None);
            offLine += Threes(new GamePlan([GamePlanFocus.RunOffThreeLine]));
            paint += Threes(new GamePlan([GamePlanFocus.ProtectPaint]));
        }

        Assert.True(offLine < baseline * 0.92, $"Threes: {offLine} against {baseline}.");
        Assert.True(paint > baseline, $"Threes: {paint} against {baseline}.");
    }

    [Fact]
    public void Crashing_the_glass_brings_more_offensive_rebounds()
    {
        int baseline = 0, crash = 0;
        for (var seed = 1; seed <= Games; seed++)
        {
            var setup = Setup(seed);
            baseline += new MatchSimulation(setup).RunToEnd().Lines(TeamSide.Home).Sum(l => l.OffensiveRebounds);
            crash += new MatchSimulation(setup with { HomePlan = new GamePlan([GamePlanFocus.CrashGlass]) }).RunToEnd().Lines(TeamSide.Home).Sum(l => l.OffensiveRebounds);
        }

        Assert.True(crash > baseline * 1.08, $"Offensive rebounds: {crash} against {baseline}.");
    }

    [Fact]
    public void A_whistle_happy_crew_calls_more_fouls_than_one_that_lets_them_play()
    {
        int strict = 0, loose = 0;
        for (var seed = 1; seed <= Games; seed++)
        {
            strict += Fouls(new MatchSimulation(Setup(seed) with { Referees = Crew(1) }).RunToEnd());
            loose += Fouls(new MatchSimulation(Setup(seed) with { Referees = Crew(-1) }).RunToEnd());
        }

        Assert.True(strict > loose * 1.15, $"Fouls: {strict} strict against {loose} loose.");

        static int Fouls(MatchResult r) => r.Lines(TeamSide.Home).Concat(r.Lines(TeamSide.Away)).Sum(l => l.PersonalFouls);
    }

    [Fact]
    public void A_short_tempered_crew_gives_technical_fouls()
    {
        var technicals = 0;
        for (var seed = 1; seed <= 60; seed++)
        {
            var sim = new MatchSimulation(Setup(seed) with { Referees = Crew(0, temper: 1) });
            sim.RunToEnd();
            technicals += sim.Events.Count(e => e.Text.Contains("echnical", StringComparison.Ordinal));
        }

        Assert.InRange(technicals, 10, 400);
    }

    [Fact]
    public void The_coach_can_argue_once_a_period_and_only_with_referees()
    {
        var noCrew = new MatchSimulation(Setup(5), SimulationMode.Live);
        noCrew.Step();
        Assert.False(noCrew.CanArgue(TeamSide.Home));

        var sim = new MatchSimulation(Setup(5) with { Referees = Crew(0, temper: 0.5) }, SimulationMode.Live);
        sim.SetAutomatic(TeamSide.Home, false);
        sim.Step();
        Assert.True(sim.CanArgue(TeamSide.Home));
        var events = sim.Events.Count;
        sim.ArgueCall(TeamSide.Home);
        Assert.True(sim.Events.Count > events);
        Assert.False(sim.CanArgue(TeamSide.Home));
        Assert.Throws<DomainValidationException>(() => sim.ArgueCall(TeamSide.Home));

        sim.RunToEndOfPeriod();
        sim.Step();
        Assert.True(sim.CanArgue(TeamSide.Home));
    }

    [Fact]
    public void A_plan_needs_its_star_and_cannot_guard_paint_and_line_together()
    {
        Assert.Throws<DomainValidationException>(() => new GamePlan([GamePlanFocus.StopStar]).Validate());
        Assert.Throws<DomainValidationException>(() => new GamePlan([GamePlanFocus.ProtectPaint, GamePlanFocus.RunOffThreeLine]).Validate());
        Assert.Throws<DomainValidationException>(() => new GamePlan([GamePlanFocus.CrashGlass, GamePlanFocus.PushTransition, GamePlanFocus.ProtectPaint]).Validate());
        Assert.Equal(2, new GamePlan([GamePlanFocus.CrashGlass, GamePlanFocus.PushTransition]).Validate().Focuses.Count);
    }

    [Fact]
    public void The_assistant_stops_a_scorer_who_carries_the_team_and_guards_the_line_against_shooters()
    {
        var star = new ScoutedPlayer(PlayerId.New(), "Star", 10, 24, 6);
        var report = new OpponentReport("Them", 10, 80, 78, 0.46, 0.36, 0.52, 9, 18, [star]);
        var plan = GamePlans.Recommend(report);
        Assert.Equal([GamePlanFocus.StopStar, GamePlanFocus.RunOffThreeLine], plan.Focuses);
        Assert.Equal(star.Id, plan.Star);

        var unknown = GamePlans.Recommend(new OpponentReport("New", 0, 0, 0, 0, 0, 0, 0, 0, []));
        Assert.Equal([GamePlanFocus.PushTransition], unknown.Focuses);
    }

    [Fact]
    public void Preparation_grows_with_the_head_coachs_tactical_knowledge() =>
        Assert.True(GamePlans.Power(90) > GamePlans.Power(50) && GamePlans.Power(0) >= 0.6 && GamePlans.Power(100) <= 1.2);

    [Fact]
    public void Referee_pools_and_crews_are_stable()
    {
        var country = Guid.NewGuid();
        var pool = Referees.Pool(country, "ESP");
        Assert.Equal(Referees.PoolSize, pool.Count);
        Assert.Equal(pool, Referees.Pool(country, "ESP"));
        var fixture = FixtureId.New();
        var crew = Referees.Crew(fixture, pool);
        Assert.Equal(Referees.CrewSize, crew.Referees.Count);
        Assert.Equal(crew.Referees, Referees.Crew(fixture, pool).Referees);
        Assert.All(pool, r => Assert.InRange(r.Strictness, -1, 1));
        Assert.False(string.IsNullOrEmpty(crew.Tendency));
    }
}
