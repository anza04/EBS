using System.Collections.Concurrent;
using Ebm.Domain.Careers;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Competitions;
using Ebm.Domain.Countries;
using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;
using Ebm.Domain.Staff;
using Ebm.Services.Clubs;
using Ebm.Services.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Services.Matches;

/// <summary>
/// Match preparation (docs/MATCH_ENGINE.md §13–14): the scouting report on the opponent, the assistant's recommended
/// game plan, the plan the user chose and the referees of a fixture.
/// </summary>
public interface IGamePlanService
{
    /// <summary>The preparation of <paramref name="clubId"/> for a fixture it plays, or <c>null</c> when it does not play it.</summary>
    Task<MatchPreparation?> GetPreparationAsync(FixtureId fixtureId, ClubId clubId, CancellationToken cancellationToken = default);

    /// <summary>Sets the club's plan for the fixture (kept for the session); <see cref="GamePlan.None"/> plays without one.</summary>
    void SetPlan(FixtureId fixtureId, ClubId clubId, GamePlan plan);

    /// <summary>
    /// The plan a club plays a fixture with: the one set, else for the career's club the assistant's recommendation,
    /// else none. <see cref="GamePlan.Power"/> is left at 1 (the match sets it from the head coach).
    /// </summary>
    Task<GamePlan> PlanForAsync(Fixture fixture, ClubId clubId, CancellationToken cancellationToken = default);

    /// <summary>The referees of a fixture: three of the competition country's pool (the home club's for international games).</summary>
    Task<RefereeCrew> RefereesAsync(Fixture fixture, CancellationToken cancellationToken = default);

    /// <summary>How each point of the club's plan went in a finished simulation of the fixture.</summary>
    Task<IReadOnlyList<GamePlanVerdict>> ReviewAsync(Fixture fixture, ClubId clubId, MatchSimulation simulation, CancellationToken cancellationToken = default);
}

/// <summary>A club's preparation for a fixture.</summary>
/// <param name="Opponents">The opponent's current players (for the player to stop), best scorers first.</param>
public sealed record MatchPreparation(
    Fixture Fixture,
    string Opponent,
    OpponentReport Report,
    GamePlan Recommended,
    GamePlan? Chosen,
    double Power,
    RefereeCrew Referees,
    IReadOnlyList<ScoutedPlayer> Opponents)
{
    public GamePlan Plan => Chosen ?? Recommended;
}

internal sealed class GamePlanService(IServiceScopeFactory scopes, IClubService clubs, GameClock clock) : IGamePlanService
{
    private readonly ConcurrentDictionary<(FixtureId, ClubId), GamePlan> _plans = new();
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<Referee>> _pools = new();

    public void SetPlan(FixtureId fixtureId, ClubId clubId, GamePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _plans[(fixtureId, clubId)] = plan.Validate();
    }

    public async Task<MatchPreparation?> GetPreparationAsync(FixtureId fixtureId, ClubId clubId, CancellationToken cancellationToken = default)
    {
        Fixture? fixture;
        string opponentName;
        double power;
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            fixture = await Repo<Fixture, FixtureId>(s).FindAsync(fixtureId, cancellationToken).ConfigureAwait(false);
            if (fixture is null || (fixture.HomeClubId != clubId && fixture.AwayClubId != clubId))
            {
                return null;
            }

            var opponentId = Opponent(fixture, clubId);
            opponentName = (await Repo<Club, ClubId>(s).FindAsync(opponentId, cancellationToken).ConfigureAwait(false))?.Name ?? "?";
            var head = (await StaffHiring.StaffAsync(s, clock.Today, clubId, [StaffRole.HeadCoach], cancellationToken).ConfigureAwait(false))
                .Select(x => x.Member).MaxBy(m => m.Ability);
            power = GamePlans.Power((head is null ? CoachProfile.Neutral : CoachProfile.Of(head)).TacticalKnowledge);
        }

        var (report, roster) = await ReportAsync(fixture, Opponent(fixture, clubId), opponentName, cancellationToken).ConfigureAwait(false);
        return new MatchPreparation(
            fixture,
            opponentName,
            report,
            GamePlans.Recommend(report, power),
            _plans.TryGetValue((fixtureId, clubId), out var chosen) ? chosen with { Power = power } : null,
            power,
            await RefereesAsync(fixture, cancellationToken).ConfigureAwait(false),
            roster);
    }

    public async Task<GamePlan> PlanForAsync(Fixture fixture, ClubId clubId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        if (_plans.TryGetValue((fixture.Id, clubId), out var chosen))
        {
            return chosen;
        }

        using (var scope = scopes.CreateScope())
        {
            var career = (await Repo<Career, CareerId>(scope.ServiceProvider).ListUntrackedAsync(null, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
            if (career is null || career.ClubId != clubId || career.AssistantManages)
            {
                return GamePlan.None;
            }
        }

        var (report, _) = await ReportAsync(fixture, Opponent(fixture, clubId), string.Empty, cancellationToken).ConfigureAwait(false);
        return GamePlans.Recommend(report);
    }

    public async Task<RefereeCrew> RefereesAsync(Fixture fixture, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var competition = await Repo<Competition, CompetitionId>(s).FindAsync(fixture.CompetitionId, cancellationToken).ConfigureAwait(false);
        var countryId = competition?.CountryId;
        if (countryId is null && competition?.Type != CompetitionType.Tournament)
        {
            countryId = (await Repo<Club, ClubId>(s).FindAsync(fixture.HomeClubId, cancellationToken).ConfigureAwait(false))?.CountryId;
        }

        var seed = countryId?.Value ?? Guid.Empty;
        if (!_pools.TryGetValue(seed, out var pool))
        {
            var code = countryId is { } id ? (await Repo<Country, CountryId>(s).FindAsync(id, cancellationToken).ConfigureAwait(false))?.Code ?? "?" : "FIBA";
            pool = _pools.GetOrAdd(seed, Referees.Pool(seed, code));
        }

        return Referees.Crew(fixture.Id, pool);
    }

    public async Task<IReadOnlyList<GamePlanVerdict>> ReviewAsync(Fixture fixture, ClubId clubId, MatchSimulation simulation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        ArgumentNullException.ThrowIfNull(simulation);
        var side = fixture.HomeClubId == clubId ? TeamSide.Home : TeamSide.Away;
        var plan = simulation.Plan(side);
        if (plan.IsEmpty || !simulation.IsFinished)
        {
            return [];
        }

        var (report, _) = await ReportAsync(fixture, Opponent(fixture, clubId), simulation.TeamName(side.Other()), cancellationToken).ConfigureAwait(false);
        var opponent = simulation.Lines(side.Other()).Select(l => (l.Player.Id, l.Player.LastName, l.ToBoxScore())).ToList();
        var offensiveRebounds = simulation.Lines(side).Sum(l => l.OffensiveRebounds);
        return GamePlans.Review(plan, report, opponent, offensiveRebounds, simulation.Analytics(side).FastBreakPoints);
    }

    /// <summary>The opponent's season before the fixture's day and its current players, best scorers first.</summary>
    private async Task<(OpponentReport Report, IReadOnlyList<ScoutedPlayer> Roster)> ReportAsync(Fixture fixture, ClubId opponentId, string name, CancellationToken cancellationToken)
    {
        var current = (await clubs.GetRosterAsync(opponentId, cancellationToken).ConfigureAwait(false))?.FirstTeam.Select(p => p.Player).ToList() ?? [];
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var fixtures = (await Repo<Fixture, FixtureId>(s).ListUntrackedAsync(
                f => f.SeasonId == fixture.SeasonId && f.Date < fixture.Date && (f.HomeClubId == opponentId || f.AwayClubId == opponentId),
                cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.Id);
        var ids = fixtures.Keys.ToList();
        var matches = ids.Count == 0 ? [] : await Repo<Match, MatchId>(s).ListUntrackedAsync(m => ids.Contains(m.FixtureId) && !m.IsForfeit, cancellationToken).ConfigureAwait(false);
        var matchIds = matches.Select(m => m.Id).ToList();
        var lines = matchIds.Count == 0 ? [] : await Repo<PlayerMatchStatistics, PlayerMatchStatisticsId>(s).ListUntrackedAsync(l => l.ClubId == opponentId && matchIds.Contains(l.MatchId), cancellationToken).ConfigureAwait(false);
        var games = matches.Count;
        double PerGame(double total) => games == 0 ? 0 : total / games;
        var allowed = matches.Sum(m => fixtures[m.FixtureId].HomeClubId == opponentId ? m.AwayScore : m.HomeScore);
        int twoA = lines.Sum(l => l.BoxScore.TwoPointAttempted), threeA = lines.Sum(l => l.BoxScore.ThreePointAttempted);
        var names = current.ToDictionary(p => p.Id, p => p.LastName);
        var scorers = lines.Where(l => names.ContainsKey(l.PlayerId)).GroupBy(l => l.PlayerId)
            .Select(g => new ScoutedPlayer(g.Key, names[g.Key], g.Count(), g.Average(l => l.BoxScore.Points), g.Average(l => l.BoxScore.ThreePointAttempted)))
            .Where(p => p.Games * 3 >= games)
            .OrderByDescending(p => p.Points).ThenBy(p => p.Id.Value).ToList();
        var report = new OpponentReport(
            name,
            games,
            PerGame(lines.Sum(l => l.BoxScore.Points)),
            PerGame(allowed),
            twoA + threeA == 0 ? 0 : threeA / (double)(twoA + threeA),
            threeA == 0 ? 0 : lines.Sum(l => l.BoxScore.ThreePointMade) / (double)threeA,
            twoA == 0 ? 0 : lines.Sum(l => l.BoxScore.TwoPointMade) / (double)twoA,
            PerGame(lines.Sum(l => l.BoxScore.OffensiveRebounds)),
            PerGame(lines.Sum(l => l.BoxScore.FreeThrowAttempted)),
            [.. scorers.Take(3)]);

        // Everyone on the roster can be the player to stop: the scorers first, then the rest by name.
        var known = scorers.Select(p => p.Id).ToHashSet();
        IReadOnlyList<ScoutedPlayer> roster = [.. scorers, .. current.Where(p => !known.Contains(p.Id)).OrderBy(p => p.LastName, StringComparer.CurrentCulture).Select(p => new ScoutedPlayer(p.Id, p.LastName, 0, 0, 0))];
        return (report, roster);
    }

    private static ClubId Opponent(Fixture fixture, ClubId clubId) => fixture.HomeClubId == clubId ? fixture.AwayClubId : fixture.HomeClubId;

    private static IRepository<TEntity, TId> Repo<TEntity, TId>(IServiceProvider services)
        where TEntity : Entity<TId>
        where TId : struct, IEntityId<TId> =>
        services.GetRequiredService<IRepository<TEntity, TId>>();
}
