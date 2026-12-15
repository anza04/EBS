using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Competitions;
using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;
using Ebm.Domain.Players.Ratings;
using Ebm.Domain.Seasons;
using Ebm.Domain.Staff;
using Ebm.Services.Chemistry;
using Ebm.Services.Clubs;
using Ebm.Services.Competitions;
using Ebm.Services.Data;
using Ebm.Services.Tactics;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Services.Matches;

/// <summary>Implements <see cref="IMatchService"/> over the rosters, the tactics and the pure <see cref="MatchSimulation"/>.</summary>
internal sealed class MatchService(
    IServiceScopeFactory scopes,
    IClubService clubs,
    ITacticsService tactics,
    IChemistryService chemistry,
    ICompetitionService competitions,
    IGamePlanService plans,
    PlayerRatingCalculator calculator) : IMatchService
{
    public async Task<IReadOnlyList<CompetitionSeason>> GetCompetitionSeasonsAsync(CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var entries = await Repo<CompetitionParticipant, CompetitionParticipantId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false);
        var competitions = (await Repo<Competition, CompetitionId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id);
        var seasons = (await Repo<Season, SeasonId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(x => x.Id);
        return
        [
            .. entries.Select(e => (e.CompetitionId, e.SeasonId)).Distinct()
                .Where(e => competitions.ContainsKey(e.CompetitionId) && seasons.ContainsKey(e.SeasonId))
                .Select(e => new CompetitionSeason(competitions[e.CompetitionId], seasons[e.SeasonId]))
                .OrderByDescending(c => c.Season.StartDate).ThenBy(c => c.Competition.Name),
        ];
    }

    public async Task<IReadOnlyList<FixtureLine>> GetFixturesAsync(CompetitionId competitionId, SeasonId seasonId, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var fixtures = await Repo<Fixture, FixtureId>(s).ListAsync(f => f.CompetitionId == competitionId && f.SeasonId == seasonId, cancellationToken).ConfigureAwait(false);
        var ids = fixtures.Select(f => f.Id).ToList();
        var matches = (await Repo<Match, MatchId>(s).ListAsync(m => ids.Contains(m.FixtureId), cancellationToken).ConfigureAwait(false)).ToDictionary(m => m.FixtureId);
        var names = (await Repo<Club, ClubId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.Name);
        return
        [
            .. fixtures.OrderBy(f => f.Date).ThenBy(f => f.Stage).ThenBy(f => f.Round).ThenBy(f => f.GameNumber)
                .Select(f => new FixtureLine(f, names.GetValueOrDefault(f.HomeClubId, "?"), names.GetValueOrDefault(f.AwayClubId, "?"), matches.GetValueOrDefault(f.Id))),
        ];
    }

    public Task<MatchPreview?> GetPreviewAsync(FixtureId fixtureId, CancellationToken cancellationToken = default) =>
        PreviewAsync(fixtureId, withStakes: true, cancellationToken);

    private async Task<MatchPreview?> PreviewAsync(FixtureId fixtureId, bool withStakes, CancellationToken cancellationToken)
    {
        if (await LoadFixtureAsync(fixtureId, cancellationToken).ConfigureAwait(false) is not var (fixture, competition, result))
        {
            return null;
        }

        List<string> homeNews = [], awayNews = [];
        var home = await SheetAsync(fixture.HomeClubId, cancellationToken, homeNews).ConfigureAwait(false);
        var away = await SheetAsync(fixture.AwayClubId, cancellationToken, awayNews).ConfigureAwait(false);
        var neutral = result is null && (await CupSetupAsync(fixture, cancellationToken).ConfigureAwait(false)).Neutral;
        return new MatchPreview(fixture, competition, home, away, result)
        {
            Outlook = MatchOutlook.Of(home, away, fixture.Date, neutral, calculator),
            HomeNews = homeNews,
            AwayNews = awayNews,
            Stakes = withStakes && result is null ? await StakesAsync(fixture, home.Name, away.Name, cancellationToken).ConfigureAwait(false) : [],
        };
    }

    /// <summary>What the game means (docs/MATCH_ENGINE.md §12.9), from the table, the season's results and the clubs' cities.</summary>
    private async Task<IReadOnlyList<MatchStake>> StakesAsync(Fixture fixture, string homeName, string awayName, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var fixtures = (await Repo<Fixture, FixtureId>(s).ListAsync(f => f.CompetitionId == fixture.CompetitionId && f.SeasonId == fixture.SeasonId, cancellationToken).ConfigureAwait(false))
            .ToDictionary(f => f.Id);
        var ids = fixtures.Keys.ToList();
        var played = (await Repo<Match, MatchId>(s).ListAsync(m => ids.Contains(m.FixtureId), cancellationToken).ConfigureAwait(false))
            .Select(m => (Match: m, Fixture: fixtures[m.FixtureId]))
            .Where(x => x.Fixture.Date <= fixture.Date && x.Fixture.Id != fixture.Id)
            .OrderBy(x => x.Fixture.Date).ThenBy(x => x.Fixture.GameNumber)
            .Select(x => new PastGame(x.Fixture.HomeClubId, x.Fixture.AwayClubId, x.Match.HomeScore, x.Match.AwayScore, x.Fixture.Stage, x.Fixture.Round))
            .ToList();
        var clubRepo = Repo<Club, ClubId>(s);
        var homeClub = await clubRepo.FindAsync(fixture.HomeClubId, cancellationToken).ConfigureAwait(false);
        var awayClub = await clubRepo.FindAsync(fixture.AwayClubId, cancellationToken).ConfigureAwait(false);
        var playoffs = (await Repo<Competition, CompetitionId>(s).FindAsync(fixture.CompetitionId, cancellationToken).ConfigureAwait(false))?.ParseRules().Playoffs;
        var table = fixture.Stage == FixtureStage.RegularSeason
            ? await competitions.GetStandingsAsync(fixture.CompetitionId, fixture.SeasonId, cancellationToken).ConfigureAwait(false)
            : [];
        return MatchStakes.Of(new StakesContext(fixture.HomeClubId, fixture.AwayClubId, homeName, awayName, fixture.Stage, fixture.Round, fixture.GameNumber, played)
        {
            HomeCity = homeClub?.City,
            AwayCity = awayClub?.City,
            Table = table,
            PlayoffCut = playoffs is null ? 0 : playoffs.FromPosition + playoffs.Teams - 1 + (playoffs.PlayIn ? 2 : 0),
            BestOf = fixture.Stage == FixtureStage.Playoffs && playoffs is not null && fixture.Round >= 1 && fixture.Round <= playoffs.BestOf.Count ? playoffs.BestOf[fixture.Round - 1] : 0,
        });
    }

    public async Task<MatchSession> StartAsync(FixtureId fixtureId, SimulationMode mode, int? seed = null, CancellationToken cancellationToken = default)
    {
        var preview = await PreviewAsync(fixtureId, withStakes: mode != SimulationMode.Instant, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException("The fixture no longer exists in the database.");
        if (preview.Result is not null)
        {
            throw new DomainValidationException("This fixture has already been played.");
        }

        var (margin, neutral) = await CupSetupAsync(preview.Fixture, cancellationToken).ConfigureAwait(false);
        var setup = new MatchSetup(preview.Home, preview.Away, seed ?? Random.Shared.Next()) { OvertimeMargin = margin, NeutralVenue = neutral, Date = preview.Fixture.Date, Stakes = preview.Stakes };
        setup = await PrepareAsync(setup, preview.Fixture, cancellationToken).ConfigureAwait(false);
        return new MatchSession(preview.Fixture, preview.Competition, new MatchSimulation(setup, mode, calculator));
    }

    /// <summary>
    /// Cup knockout games: the second leg of a tie goes to overtime while the aggregate is level (the home − away
    /// margin equal to the first-leg margin of today's away side, docs/CUP_FORMATS.md), and a round of the rules
    /// marked neutral has no home advantage. (0, false) for every other game.
    /// </summary>
    private async Task<(int Margin, bool Neutral)> CupSetupAsync(Fixture fixture, CancellationToken cancellationToken)
    {
        if (fixture.Stage != FixtureStage.Cup)
        {
            return (0, false);
        }

        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (fixture.GameNumber != 2)
        {
            var rounds = (await Repo<Competition, CompetitionId>(s).FindAsync(fixture.CompetitionId, cancellationToken).ConfigureAwait(false))?.ParseRules().Cup?.Rounds;
            return (0, rounds is not null && fixture.Round <= rounds.Count && rounds[fixture.Round - 1].Neutral);
        }

        var first = (await Repo<Fixture, FixtureId>(s).ListAsync(
                f => f.CompetitionId == fixture.CompetitionId && f.SeasonId == fixture.SeasonId && f.Stage == FixtureStage.Cup && f.Round == fixture.Round
                    && f.GameNumber == 1 && f.HomeClubId == fixture.AwayClubId && f.AwayClubId == fixture.HomeClubId,
                cancellationToken).ConfigureAwait(false)).SingleOrDefault();
        var result = first is null ? null
            : (await Repo<Match, MatchId>(s).ListAsync(m => m.FixtureId == first.Id, cancellationToken).ConfigureAwait(false)).SingleOrDefault();
        return (result is null ? 0 : result.HomeScore - result.AwayScore, false);
    }

    public async Task<MatchId> SaveAsync(MatchSession session, CancellationToken cancellationToken = default) =>
        (await SaveCoreAsync(session, cancellationToken).ConfigureAwait(false)).Id;

    public async Task<Match> PlayOrForfeitAsync(FixtureId fixtureId, int? seed = null, CancellationToken cancellationToken = default)
    {
        var (fixture, competition, result) = await LoadFixtureAsync(fixtureId, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException("The fixture no longer exists in the database.");
        if (result is not null)
        {
            throw new DomainValidationException("This fixture has already been played.");
        }

        var home = await TrySheetAsync(fixture.HomeClubId, cancellationToken).ConfigureAwait(false);
        var away = await TrySheetAsync(fixture.AwayClubId, cancellationToken).ConfigureAwait(false);
        if (home is not null && away is not null)
        {
            var (margin, neutral) = await CupSetupAsync(fixture, cancellationToken).ConfigureAwait(false);
            var setup = await PrepareAsync(new MatchSetup(home, away, seed ?? Random.Shared.Next()) { OvertimeMargin = margin, NeutralVenue = neutral, Date = fixture.Date }, fixture, cancellationToken).ConfigureAwait(false);
            var simulation = new MatchSimulation(setup, SimulationMode.Instant, calculator);
            simulation.RunToEnd();
            return await SaveCoreAsync(new MatchSession(fixture, competition, simulation), cancellationToken).ConfigureAwait(false);
        }

        // A club that cannot field five players loses 20-0 (if neither can, the home side forfeits).
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var homeForfeits = home is null;
        var match = await CompetitionService.AddResultAsync(
            s,
            fixtureId,
            homeForfeits ? 0 : Match.ForfeitScore,
            homeForfeits ? Match.ForfeitScore : 0,
            0,
            cancellationToken,
            forfeit: true).ConfigureAwait(false);
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return match;
    }

    private async Task<Match> SaveCoreAsync(MatchSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.IsSaved)
        {
            throw new DomainValidationException("This match has already been saved.");
        }

        var result = session.Simulation.Result();
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var match = await CompetitionService.AddResultAsync(s, session.Fixture.Id, result.HomeScore, result.AwayScore, result.Overtimes, cancellationToken).ConfigureAwait(false);
        match.SetTacticalNotes(result.TacticalNotes);
        var statistics = Repo<PlayerMatchStatistics, PlayerMatchStatisticsId>(s);
        foreach (var side in TeamSides.Both)
        {
            var club = session.Simulation.Setup.Sheet(side).ClubId;
            foreach (var line in result.Lines(side).Where(l => l.SecondsPlayed > 0))
            {
                statistics.Add(new PlayerMatchStatistics(PlayerMatchStatisticsId.New(), match.Id, line.Player.Id, club, line.ToBoxScore()));
            }
        }

        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        session.IsSaved = true;
        return match;
    }

    public async Task<MatchReport> PlayAsync(FixtureId fixtureId, int? seed = null, CancellationToken cancellationToken = default)
    {
        var session = await StartAsync(fixtureId, SimulationMode.Instant, seed, cancellationToken).ConfigureAwait(false);
        session.Simulation.RunToEnd();
        var id = await SaveAsync(session, cancellationToken).ConfigureAwait(false);
        return (await GetReportAsync(id, cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<MatchReport?> GetReportAsync(MatchId matchId, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await Repo<Match, MatchId>(s).FindAsync(matchId, cancellationToken).ConfigureAwait(false) is not { } match)
        {
            return null;
        }

        var fixture = (await Repo<Fixture, FixtureId>(s).FindAsync(match.FixtureId, cancellationToken).ConfigureAwait(false))!;
        var competition = (await Repo<Competition, CompetitionId>(s).FindAsync(fixture.CompetitionId, cancellationToken).ConfigureAwait(false))?.Name ?? string.Empty;
        var home = (await Repo<Club, ClubId>(s).FindAsync(fixture.HomeClubId, cancellationToken).ConfigureAwait(false))!;
        var away = (await Repo<Club, ClubId>(s).FindAsync(fixture.AwayClubId, cancellationToken).ConfigureAwait(false))!;
        var lines = await Repo<PlayerMatchStatistics, PlayerMatchStatisticsId>(s).ListAsync(x => x.MatchId == matchId, cancellationToken).ConfigureAwait(false);
        var playerIds = lines.Select(l => l.PlayerId).ToList();
        var players = (await Repo<Player, PlayerId>(s).ListAsync(p => playerIds.Contains(p.Id), cancellationToken).ConfigureAwait(false)).ToDictionary(p => p.Id);

        IReadOnlyList<BoxScoreLine> Side(ClubId club) =>
        [
            .. lines.Where(l => l.ClubId == club)
                .Select(l => new BoxScoreLine(l.PlayerId, players.GetValueOrDefault(l.PlayerId)?.FullName ?? "?", l.BoxScore, players.GetValueOrDefault(l.PlayerId)?.FaceUrl))
                .OrderByDescending(l => l.BoxScore.Minutes).ThenBy(l => l.Player),
        ];

        return new MatchReport(match, fixture, competition, home, away, Side(home.Id), Side(away.Id));
    }

    public async Task<ClubSeasonStatistics?> GetClubSeasonStatisticsAsync(ClubId clubId, SeasonId? seasonId = null, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await Repo<Club, ClubId>(s).FindAsync(clubId, cancellationToken).ConfigureAwait(false) is not { } club)
        {
            return null;
        }

        var fixtures = await Repo<Fixture, FixtureId>(s).ListAsync(f => f.HomeClubId == clubId || f.AwayClubId == clubId, cancellationToken).ConfigureAwait(false);
        var fixtureIds = fixtures.Select(f => f.Id).ToList();
        var matches = await Repo<Match, MatchId>(s).ListAsync(m => fixtureIds.Contains(m.FixtureId), cancellationToken).ConfigureAwait(false);
        var seasonIds = fixtures.Select(f => f.SeasonId).Distinct().ToList();
        var seasons = (await Repo<Season, SeasonId>(s).ListAsync(x => seasonIds.Contains(x.Id), cancellationToken).ConfigureAwait(false))
            .OrderByDescending(x => x.StartDate).ToList();

        var fixtureById = fixtures.ToDictionary(f => f.Id);
        var playedSeasons = matches.Select(m => fixtureById[m.FixtureId].SeasonId).ToHashSet();
        var season = seasonId is { } wanted
            ? seasons.FirstOrDefault(x => x.Id == wanted)
            : seasons.FirstOrDefault(x => playedSeasons.Contains(x.Id)) ?? seasons.FirstOrDefault();
        if (season is null)
        {
            return new ClubSeasonStatistics(club, seasons, null, [], []);
        }

        var seasonMatches = matches.Where(m => fixtureById[m.FixtureId].SeasonId == season.Id).ToDictionary(m => m.Id, m => fixtureById[m.FixtureId].CompetitionId);
        var matchIds = seasonMatches.Keys.ToList();
        var lines = await Repo<PlayerMatchStatistics, PlayerMatchStatisticsId>(s)
            .ListAsync(x => x.ClubId == clubId && matchIds.Contains(x.MatchId), cancellationToken).ConfigureAwait(false);
        var playerIds = lines.Select(l => l.PlayerId).Distinct().ToList();
        var names = (await Repo<Player, PlayerId>(s).ListAsync(p => playerIds.Contains(p.Id), cancellationToken).ConfigureAwait(false)).ToDictionary(p => p.Id, p => p.FullName);
        var competitionIds = fixtures.Where(f => f.SeasonId == season.Id).Select(f => f.CompetitionId).Distinct().ToList();
        var competitions = (await Repo<Competition, CompetitionId>(s).ListAsync(c => competitionIds.Contains(c.Id), cancellationToken).ConfigureAwait(false))
            .OrderBy(c => c.Name).ToList();

        return new ClubSeasonStatistics(
            club,
            seasons,
            season,
            competitions,
            [.. lines.Select(l => new SeasonStatLine(l.PlayerId, names.GetValueOrDefault(l.PlayerId, "?"), seasonMatches[l.MatchId], l.BoxScore))]);
    }

    private async Task<(Fixture Fixture, string Competition, Match? Result)?> LoadFixtureAsync(FixtureId fixtureId, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await Repo<Fixture, FixtureId>(s).FindAsync(fixtureId, cancellationToken).ConfigureAwait(false) is not { } fixture)
        {
            return null;
        }

        var competition = (await Repo<Competition, CompetitionId>(s).FindAsync(fixture.CompetitionId, cancellationToken).ConfigureAwait(false))?.Name ?? string.Empty;
        var result = (await Repo<Match, MatchId>(s).ListAsync(m => m.FixtureId == fixtureId, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        return (fixture, competition, result);
    }

    /// <summary>The club's matchday squad, or <c>null</c> when it cannot field enough players.</summary>
    private async Task<TeamSheet?> TrySheetAsync(ClubId clubId, CancellationToken cancellationToken)
    {
        try
        {
            return await SheetAsync(clubId, cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<TeamSheet> SheetAsync(ClubId clubId, CancellationToken cancellationToken, List<string>? news = null)
    {
        var roster = await clubs.GetRosterAsync(clubId, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException("A club of this fixture no longer exists in the database.");
        news?.AddRange(roster.Players
            .Where(p => p.Player.InjuryStatus != InjuryStatus.Healthy)
            .Select(p => p.Player.InjuryStatus == InjuryStatus.Injured
                ? $"{p.Player.FullName} is out{(p.Player.InjuryReturnDate is { } back ? $" until {back:d}" : string.Empty)}."
                : $"{p.Player.FullName} is doubtful."));
        var teamTactics = await tactics.GetMatchTacticsAsync(clubId, cancellationToken).ConfigureAwait(false);
        var sheet = TeamSheet.Pick(
            clubId,
            roster.Club.Name,
            roster.Players.Select(p => (p.Player, p.Role, p.LineupPosition, p.RotationOrder)),
            teamTactics,
            calculator);

        // Team chemistry (docs/CHEMISTRY.md §6) of the named core; the head coach (docs/STAFF.md §5).
        CoachProfile coach;
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            coach = (await StaffHiring.StaffAsync(s, s.GetRequiredService<GameClock>().Today, clubId, [StaffRole.HeadCoach], cancellationToken).ConfigureAwait(false))
                .Select(x => x.Member).MaxBy(m => m.Ability) is { } head ? CoachProfile.Of(head) : CoachProfile.Neutral;
        }

        return sheet with { Chemistry = (await chemistry.RateAsync(sheet, cancellationToken).ConfigureAwait(false)).Score, Coach = coach };
    }

    /// <summary>The sides' game plans, prepared as well as their head coaches know how, and the referees (docs/MATCH_ENGINE.md §13–14).</summary>
    private async Task<MatchSetup> PrepareAsync(MatchSetup setup, Fixture fixture, CancellationToken cancellationToken)
    {
        var home = await plans.PlanForAsync(fixture, fixture.HomeClubId, cancellationToken).ConfigureAwait(false);
        var away = await plans.PlanForAsync(fixture, fixture.AwayClubId, cancellationToken).ConfigureAwait(false);
        return setup with
        {
            HomePlan = home.IsEmpty ? home : home with { Power = GamePlans.Power(setup.Home.Coach.TacticalKnowledge) },
            AwayPlan = away.IsEmpty ? away : away with { Power = GamePlans.Power(setup.Away.Coach.TacticalKnowledge) },
            Referees = await plans.RefereesAsync(fixture, cancellationToken).ConfigureAwait(false),
        };
    }

    private static IRepository<TEntity, TId> Repo<TEntity, TId>(IServiceProvider services)
        where TEntity : Entity<TId>
        where TId : struct, IEntityId<TId> =>
        services.GetRequiredService<IRepository<TEntity, TId>>();
}
