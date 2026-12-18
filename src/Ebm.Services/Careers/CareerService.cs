using Ebm.Domain.Careers;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Competitions;
using Ebm.Domain.Competitions.Engine;
using Ebm.Domain.Contracts;
using Ebm.Domain.Finances;
using Ebm.Domain.Management;
using Ebm.Domain.Matches;
using Ebm.Domain.Players;
using Ebm.Domain.Seasons;
using Ebm.Services.Chemistry;
using Ebm.Services.Clubs;
using Ebm.Services.Competitions;
using Ebm.Services.Data;
using Ebm.Services.Development;
using Ebm.Services.Finances;
using Ebm.Services.History;
using Ebm.Services.Medical;
using Ebm.Services.Management;
using Ebm.Services.Matches;
using Ebm.Services.News;
using Ebm.Services.Office;
using Ebm.Services.Scouting;
using Ebm.Services.Transfers;
using Microsoft.Extensions.DependencyInjection;

using Ebm.Services.Contracts;

namespace Ebm.Services.Careers;

/// <summary>Implements <see cref="ICareerService"/> by driving the competition, match and transfer services day by day.</summary>
internal sealed class CareerService(
    IServiceScopeFactory scopes,
    ICompetitionService competitions,
    IMatchService matches,
    ITransferService transfers,
    IClubManagementService management,
    IScoutingService scouting,
    IDevelopmentService development,
    IMedicalService medical,
    IFinanceService finances,
    IContractService contracts,
    IChemistryService chemistry,
    IStaffService staff,
    INewsService news,
    IHistoryService history,
    IOfficeService office,
    IAcademyService academy,
    FinanceModel financeModel,
    GameClock clock) : ICareerService
{
    /// <summary>A new career starts this many days before its season, so the squad can be prepared.</summary>
    public const int PreseasonDays = 7;

    /// <summary>The preseason transfer window opens this many days before a season starts.</summary>
    public const int PreseasonWindowDays = 14;

    public async Task<CareerState?> LoadAsync(CancellationToken cancellationToken = default)
    {
        var career = await FindCareerAsync(cancellationToken).ConfigureAwait(false);
        clock.Set(career?.CurrentDate);
        if (career is null)
        {
            return null;
        }

        // Careers saved before Step 23 get their season budgets on load.
        await finances.PlanBudgetsAsync(career.SeasonId, null, cancellationToken).ConfigureAwait(false);
        return await StateAsync(career, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CareerClubOption>> GetClubOptionsAsync(CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await FirstLeagueSeasonAsync(s, cancellationToken).ConfigureAwait(false) is not { } season)
        {
            return [];
        }

        var leagues = await LeagueCompetitionsAsync(s, season.Id, cancellationToken).ConfigureAwait(false);
        var entries = await Repo<CompetitionParticipant, CompetitionParticipantId>(s).ListAsync(p => p.SeasonId == season.Id, cancellationToken).ConfigureAwait(false);
        var clubs = (await Repo<Club, ClubId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id);
        return
        [
            .. entries.Where(e => leagues.ContainsKey(e.CompetitionId) && clubs.ContainsKey(e.ClubId))
                .Select(e => new CareerClubOption(clubs[e.ClubId], leagues[e.CompetitionId].Name, clubs[e.ClubId].Reputation))
                .OrderByDescending(o => o.Reputation).ThenBy(o => o.Club.Name),
        ];
    }

    public Task<CareerState> StartAsync(ClubId clubId, string managerName, CancellationToken cancellationToken = default) =>
        StartAsync(clubId, managerName, null, cancellationToken);

    public Task<CareerState> StartAsync(ClubId clubId, string managerName, StartingStandings? standings, CancellationToken cancellationToken = default) =>
        StartAsync(clubId, managerName, standings, false, cancellationToken);

    public async Task<CareerState> StartAsync(ClubId clubId, string managerName, StartingStandings? standings, bool skipStoredRosterMoves, CancellationToken cancellationToken = default)
    {
        Season season;
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            if ((await Repo<Career, CareerId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).Count > 0)
            {
                throw new DomainValidationException("This game database already has a career.");
            }

            season = await FirstLeagueSeasonAsync(s, cancellationToken).ConfigureAwait(false)
                ?? throw new DomainValidationException("No season has clubs entered in a league: import or create one first.");
        }

        if ((await GetClubOptionsAsync(cancellationToken).ConfigureAwait(false)).All(o => o.Club.Id != clubId))
        {
            throw new DomainValidationException($"The club does not play in a league of season {season.Name}.");
        }

        var startDate = standings?.Date ?? season.StartDate.AddDays(-PreseasonDays);
        if (skipStoredRosterMoves)
        {
            await SkipStoredRosterMovesAsync(season, startDate, cancellationToken).ConfigureAwait(false);
        }

        await competitions.QualifyAsync(season.Id, cancellationToken).ConfigureAwait(false);
        if (standings is null)
        {
            await ScheduleLeaguesAsync(season.Id, null, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await ResumeFromStandingsAsync(season, standings, cancellationToken).ConfigureAwait(false);
        }

        var career = new Career(CareerId.New(), managerName, clubId, season.Id, startDate);
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;

            // A new manager's reputation starts a little below his club's (docs/OFFICE.md §3).
            var reputation = (await Repo<Club, ClubId>(s).FindAsync(clubId, cancellationToken).ConfigureAwait(false))?.Reputation ?? Club.DefaultReputation;
            career.ChangeReputation(Math.Max(20, reputation - 10) - career.ManagerReputation);
            Repo<Career, CareerId>(s).Add(career);
            await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        clock.Set(career.CurrentDate);
        await transfers.ProcessTransferDatesAsync(cancellationToken).ConfigureAwait(false);
        await management.SetObjectivesAsync(season.Id, cancellationToken).ConfigureAwait(false);
        // Staff first (docs/STAFF.md §6): the head coaches shape the AI tactics.
        await staff.SupplyMarketAsync(cancellationToken).ConfigureAwait(false);
        await scouting.HireMissingScoutsAsync(cancellationToken).ConfigureAwait(false);
        await development.HireMissingCoachesAsync(cancellationToken).ConfigureAwait(false);
        await medical.HireMissingPhysiosAsync(cancellationToken).ConfigureAwait(false);
        await management.PlanTacticsAsync([clubId], cancellationToken).ConfigureAwait(false);
        await finances.PlanBudgetsAsync(season.Id, null, cancellationToken).ConfigureAwait(false);
        await management.PlanTrainingAsync([clubId], cancellationToken).ConfigureAwait(false);
        if (standings is not null)
        {
            await PlayCupsUpToAsync(season.Id, career.CurrentDate, cancellationToken).ConfigureAwait(false);
        }

        await news.ProcessSeasonStartAsync(season.Id, clubId, career.CurrentDate, cancellationToken).ConfigureAwait(false);
        return await StateAsync(career, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Drops the roster moves the dataset holds for the rest of <paramref name="season"/> after <paramref name="startDate"/>
    /// (docs/SEASON_LIFECYCLE.md §9): later player contracts and club spells are removed, player contracts ending
    /// within the season are extended to its end. Moves after the season (renewals, next year's signings) are kept.
    /// </summary>
    private async Task SkipStoredRosterMovesAsync(Season season, DateOnly startDate, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var contracts = Repo<Contract, ContractId>(s);
        foreach (var contract in await contracts.ListAsync(c => c.PlayerId != null && c.EndDate > startDate && c.StartDate <= season.EndDate, cancellationToken).ConfigureAwait(false))
        {
            if (contract.StartDate > startDate)
            {
                contracts.Remove(contract);
            }
            else if (contract.EndDate < season.EndDate && contract.TerminationDate is null && season.EndDate <= contract.StartDate.AddYears(Contract.MaxLengthYears))
            {
                contract.UpdateTerms(contract.StartDate, season.EndDate, contract.AnnualSalary);
            }
        }

        var spells = Repo<PlayerClubHistoryEntry, PlayerClubHistoryEntryId>(s);
        foreach (var spell in await spells.ListAsync(h => h.StartDate > startDate && h.StartDate <= season.EndDate, cancellationToken).ConfigureAwait(false))
        {
            spells.Remove(spell);
        }

        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A career started from standings (docs/SEASON_LIFECYCLE.md §8): the cups and international competitions keep
    /// their calendar, so every game dated before <paramref name="date"/> is played now, as AI games (the user's
    /// club included), drawing and advancing the cups as results come in. The leagues have no game before that date.
    /// </summary>
    private async Task PlayCupsUpToAsync(SeasonId seasonId, DateOnly date, CancellationToken cancellationToken)
    {
        while (true)
        {
            IReadOnlyList<Competition> season;
            using (var scope = scopes.CreateScope())
            {
                season = [.. (await SeasonCompetitionsAsync(scope.ServiceProvider, seasonId, cancellationToken).ConfigureAwait(false)).Values];
            }

            foreach (var competition in season.OrderBy(c => c.Id.Value))
            {
                await competitions.AdvanceAsync(competition.Id, seasonId, cancellationToken).ConfigureAwait(false);
            }

            List<Fixture> due;
            using (var scope = scopes.CreateScope())
            {
                due =
                [
                    .. (await UnplayedFixturesAsync(scope.ServiceProvider, seasonId, cancellationToken).ConfigureAwait(false))
                        .Where(f => f.Date < date)
                        .OrderBy(f => f.Date).ThenBy(f => f.CompetitionId.Value).ThenBy(f => f.Round).ThenBy(f => f.GameNumber),
                ];
            }

            if (due.Count == 0)
            {
                return;
            }

            // One calendar day at a time, so the next round is drawn from this day's results.
            var day = due[0].Date;
            var today = due.TakeWhile(f => f.Date == day).ToList();
            await management.PrepareMatchdayAsync([.. today.SelectMany(f => new[] { f.HomeClubId, f.AwayClubId }).Distinct()], cancellationToken).ConfigureAwait(false);
            foreach (var fixture in today)
            {
                await matches.PlayOrForfeitAsync(fixture.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<GameDayReport> AdvanceDayAsync(CancellationToken cancellationToken = default)
    {
        var career = await RequireCareerAsync(cancellationToken).ConfigureAwait(false);
        if (career.IsSacked)
        {
            throw new DomainValidationException("You have been sacked: accept a job offer in the office to continue.");
        }

        var today = career.CurrentDate;
        List<(Fixture Fixture, string Competition)> due;
        Dictionary<ClubId, string> names;
        IReadOnlyList<Competition> leagues;
        bool windowOpens, seasonEnds;
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            leagues = [.. (await SeasonCompetitionsAsync(s, career.SeasonId, cancellationToken).ConfigureAwait(false)).Values];
            var unplayed = await UnplayedFixturesAsync(s, career.SeasonId, cancellationToken).ConfigureAwait(false);
            if (!career.AssistantManages && unplayed.Any(f => f.Date <= today && IsClubFixture(f, career.ClubId)))
            {
                throw new DomainValidationException("Your club plays today: play the match first.");
            }

            var byId = leagues.ToDictionary(c => c.Id);
            due =
            [
                .. unplayed.Where(f => f.Date <= today && byId.ContainsKey(f.CompetitionId))
                    .OrderBy(f => f.Date).ThenBy(f => f.CompetitionId.Value).ThenBy(f => f.Round).ThenBy(f => f.GameNumber)
                    .Select(f => (f, byId[f.CompetitionId].Name)),
            ];
            names = (await Repo<Club, ClubId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.Name);
            var seasons = await Repo<Season, SeasonId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false);
            seasonEnds = seasons.Any(x => x.EndDate == today);
            windowOpens = seasonEnds || seasons.Any(x => x.StartDate.AddDays(-PreseasonWindowDays) == today);
        }

        // AI coaches name their matchday squads; the user's club plays with the roles the user set.
        var lineups = await management.PrepareMatchdayAsync(
            [.. due.SelectMany(d => new[] { d.Fixture.HomeClubId, d.Fixture.AwayClubId }).Distinct().Where(c => career.AssistantManages || c != career.ClubId)],
            cancellationToken).ConfigureAwait(false);
        var results = new List<PlayedFixture>();
        foreach (var (fixture, competition) in due)
        {
            var match = await matches.PlayOrForfeitAsync(fixture.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
            results.Add(new PlayedFixture(competition, names.GetValueOrDefault(fixture.HomeClubId, "?"), names.GetValueOrDefault(fixture.AwayClubId, "?"), match));
        }

        var scheduled = 0;
        foreach (var league in leagues)
        {
            scheduled += (await competitions.AdvanceAsync(league.Id, career.SeasonId, cancellationToken).ConfigureAwait(false)).FixturesCreated;
        }

        // Training (docs/DEVELOPMENT.md §1): AI clubs plan on Mondays; fitness daily, development weekly, retirement at season end.
        ClubId[] managed = career.AssistantManages ? [] : [career.ClubId];
        if (today.DayOfWeek == DayOfWeek.Monday)
        {
            // The staff market is topped up before the AI clubs recruit staff (docs/STAFF.md §6).
            await staff.SupplyMarketAsync(cancellationToken).ConfigureAwait(false);
            await management.PlanTrainingAsync(managed, cancellationToken).ConfigureAwait(false);
        }

        // Every match of the day counts, the user's own (played before the day moves on) included.
        var playedToday = await PlayedOnAsync(today, cancellationToken).ConfigureAwait(false);
        var developmentDay = await development.ProcessDayAsync(playedToday, cancellationToken).ConfigureAwait(false);

        // Medical (docs/INJURIES.md): recovery, then injuries from today's matches and training.
        var medicalDay = await medical.ProcessDayAsync(playedToday, cancellationToken).ConfigureAwait(false);
        var seasonEnd = seasonEnds ? await development.ProcessSeasonEndAsync(cancellationToken).ConfigureAwait(false) : null;

        // The long-term world (docs/HISTORY.md): retired players enter the hall of fame or start coaching; academies produce youth players.
        WorldYear? world = null;
        if (seasonEnd is not null)
        {
            var retirements = await history.ProcessRetirementsAsync([.. seasonEnd.Retired.Select(r => r.PlayerId)], today, cancellationToken).ConfigureAwait(false);
            var academies = managed.ToDictionary(c => c, _ => career.AcademyLevel);
            world = new WorldYear(retirements, await history.ProcessYouthIntakeAsync(today, managed, cancellationToken, academies).ConfigureAwait(false));
        }

        // The manager's office and the youth academy (docs/OFFICE.md): the board judges the day, promises fall due.
        var officeDay = await office.ProcessDayAsync(today, playedToday, cancellationToken).ConfigureAwait(false);
        var youthCup = await academy.ProcessDayAsync(today, cancellationToken).ConfigureAwait(false);

        var money = await MoveCareerAsync(career.Id, today, cancellationToken).ConfigureAwait(false);
        var changes = await transfers.ProcessTransferDatesAsync(cancellationToken).ConfigureAwait(false);
        var scoutingDay = await scouting.ProcessDayAsync(cancellationToken).ConfigureAwait(false);

        // Playing-time promises (docs/CONTRACTS.md §4.6): each contract is reviewed every 28 days.
        var promises = await contracts.ReviewPromisesAsync(cancellationToken).ConfigureAwait(false);

        // Dressing room (docs/CHEMISTRY.md §3–4): morale and relationships every Monday, after the week's games.
        var chemistryWeek = today.DayOfWeek == DayOfWeek.Monday ? await chemistry.ProcessWeekAsync(cancellationToken).ConfigureAwait(false) : null;

        // Transfer windows: the last day of a season and two weeks before a season for every AI club; on any Monday for the
        // AI clubs short of players only (the others are left out as if managed).
        IReadOnlyCollection<ClubId> windowManaged = managed;
        if (!windowOpens && today.DayOfWeek == DayOfWeek.Monday)
        {
            var shortOf = (await management.ClubsShortOfPlayersAsync(managed, cancellationToken).ConfigureAwait(false)).ToHashSet();
            windowOpens = shortOf.Count > 0;
            windowManaged = [.. names.Keys.Where(id => !shortOf.Contains(id))];
        }

        TransferWindowReport? window = null;
        int releases = 0, planned = 0, renewals = 0, emergency = 0, created = 0;
        if (windowOpens)
        {
            created = await management.ReplenishFreeAgentsAsync(cancellationToken).ConfigureAwait(false);
            window = await transfers.RunAiTransferWindowAsync(windowManaged, cancellationToken).ConfigureAwait(false);
            releases = await management.ReleaseSurplusAsync(windowManaged, cancellationToken).ConfigureAwait(false);
            emergency = await management.FillSquadsAsync(windowManaged, cancellationToken).ConfigureAwait(false);
            planned = await management.PlanTacticsAsync(windowManaged, cancellationToken).ConfigureAwait(false);
        }

        if (today.AddDays(1).Day == 1)
        {
            renewals = await management.RenewContractsAsync(managed, cancellationToken).ConfigureAwait(false);
        }

        // News (docs/NEWS.md): written last, from everything that happened today.
        var newsDay = await news.ProcessDayAsync(today, career.SeasonId, career.ClubId, cancellationToken).ConfigureAwait(false);

        return new GameDayReport(today, results, scheduled, changes, window, new ManagementDay(lineups, planned, renewals, releases, emergency, created, money.Salaries, money.Income, money.Costs), scoutingDay, developmentDay, seasonEnd, medicalDay, promises, chemistryWeek, newsDay, world)
        {
            Office = officeDay,
            YouthCup = youthCup,
        };
    }

    /// <summary>The matches played (not forfeited) on <paramref name="day"/>.</summary>
    private async Task<IReadOnlyList<MatchId>> PlayedOnAsync(DateOnly day, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        List<FixtureId> fixtures = [.. (await Repo<Fixture, FixtureId>(s).ListAsync(f => f.Date == day, cancellationToken).ConfigureAwait(false)).Select(f => f.Id)];
        return fixtures.Count == 0
            ? []
            : [.. (await Repo<Match, MatchId>(s).ListAsync(m => fixtures.Contains(m.FixtureId) && !m.IsForfeit, cancellationToken).ConfigureAwait(false)).Select(m => m.Id)];
    }

    public async Task<CalendarReport> ContinueAsync(int maxDays = 366, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDays, 1);
        var state = await StateAsync(await RequireCareerAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        if (state.SeasonComplete)
        {
            throw new DomainValidationException($"The {state.Season.Name} season is complete: start the next season to continue.");
        }

        var days = new List<GameDayReport>();
        while (true)
        {
            if (state.MatchToday)
            {
                return new CalendarReport(days, CalendarStop.UserMatch, state);
            }

            if (state.SeasonComplete)
            {
                return new CalendarReport(days, CalendarStop.SeasonComplete, state);
            }

            if (days.Count == maxDays)
            {
                return new CalendarReport(days, CalendarStop.DayLimit, state);
            }

            if (state.Career.IsSacked)
            {
                return new CalendarReport(days, CalendarStop.Sacked, state);
            }

            days.Add(await AdvanceDayAsync(cancellationToken).ConfigureAwait(false));
            state = await StateAsync(await RequireCareerAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<CareerState> SetAssistantAsync(bool manages, CancellationToken cancellationToken = default)
    {
        var career = await RequireCareerAsync(cancellationToken).ConfigureAwait(false);
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            career = (await Repo<Career, CareerId>(s).FindAsync(career.Id, cancellationToken).ConfigureAwait(false))!;
            career.SetAssistant(manages);
            await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (manages)
        {
            await management.PlanTacticsAsync([], cancellationToken).ConfigureAwait(false);
        }

        return await StateAsync(career, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Match> PlayUserMatchAsync(CancellationToken cancellationToken = default)
    {
        var state = await StateAsync(await RequireCareerAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        if (!state.MatchToday)
        {
            throw new DomainValidationException("Your club does not play today.");
        }

        return await matches.PlayOrForfeitAsync(state.NextFixture!.Fixture.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<SeasonReview> GetSeasonReviewAsync(CancellationToken cancellationToken = default)
    {
        var career = await RequireCareerAsync(cancellationToken).ConfigureAwait(false);
        return await ReviewAsync(career, career.SeasonId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CareerState> StartNextSeasonAsync(CancellationToken cancellationToken = default)
    {
        var career = await RequireCareerAsync(cancellationToken).ConfigureAwait(false);
        var state = await StateAsync(career, cancellationToken).ConfigureAwait(false);
        if (!state.SeasonComplete)
        {
            throw new DomainValidationException($"The {state.Season.Name} season is not finished yet.");
        }

        var current = state.Season;

        // The board judges the season before setting the next objectives; renewed sponsorship deals follow the verdict.
        var review = await ReviewAsync(career, current.Id, cancellationToken).ConfigureAwait(false);
        var objectivesMet = review.Competitions
            .SelectMany(c => c.Objectives)
            .GroupBy(o => o.Club.Id)
            .ToDictionary(g => g.Key, g => g.All(o => o.Met));

        // The board's verdict on the manager (docs/OFFICE.md §1): confidence, reputation, sacking or job offers.
        var champion = review.Competitions.Any(c => c.Competition.Type == CompetitionType.League && c.UserPosition is not null && c.Champion == state.Club.Name);
        await office.ProcessSeasonEndAsync(objectivesMet.TryGetValue(career.ClubId, out var met) && met, champion, cancellationToken).ConfigureAwait(false);

        // Awards (judged on the reputations the season started from), league snapshots and reputation drift (docs/HISTORY.md).
        await history.ProcessSeasonEndAsync(current.Id, career.CurrentDate, cancellationToken).ConfigureAwait(false);

        // The season's verdict moves every club's reputation before next season's objectives are set (docs/NEWS.md §4).
        await news.ProcessSeasonEndAsync(current.Id, objectivesMet, career.CurrentDate, cancellationToken).ConfigureAwait(false);

        // AI clubs that missed their objectives replace the head coach (docs/STAFF.md §6).
        if (await staff.ReviewHeadCoachesAsync(objectivesMet, career.AssistantManages ? [] : [career.ClubId], cancellationToken).ConfigureAwait(false) > 0)
        {
            await development.HireMissingCoachesAsync(cancellationToken).ConfigureAwait(false);
        }

        Season next;
        Dictionary<CompetitionId, List<ClubId>> nextEntries;
        Dictionary<CompetitionId, int> firstRoundOffsets = [];
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            var seasons = Repo<Season, SeasonId>(s);
            next = (await seasons.ListAsync(x => x.StartDate == current.StartDate.AddYears(1), cancellationToken).ConfigureAwait(false)).FirstOrDefault()
                ?? SeasonCalendar.Next(current, SeasonId.New());
            if (await seasons.FindAsync(next.Id, cancellationToken).ConfigureAwait(false) is null)
            {
                seasons.Add(next);
                await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            var entries = await Repo<CompetitionParticipant, CompetitionParticipantId>(s).ListAsync(p => p.SeasonId == current.Id, cancellationToken).ConfigureAwait(false);
            var qualifying = (await Repo<Competition, CompetitionId>(s).ListAsync(c => c.Type == CompetitionType.Cup, cancellationToken).ConfigureAwait(false))
                .Where(c => c.ParseRules().Cup is { } cup && (cup.Qualification is not null || cup.Entry is not null))
                .Select(c => c.Id)
                .ToHashSet();
            nextEntries = entries.Where(e => !qualifying.Contains(e.CompetitionId))
                .GroupBy(e => e.CompetitionId).ToDictionary(g => g.Key, g => g.Select(e => e.ClubId).ToList());

            // Promotion and relegation between the divisions of each league.
            var leagues = await LeagueCompetitionsAsync(s, current.Id, cancellationToken).ConfigureAwait(false);
            var divisions = (await Repo<Division, DivisionId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(d => d.Id);
            foreach (var league in leagues.Values.Where(c => c.DivisionId is { } d && divisions.ContainsKey(d)).GroupBy(c => divisions[c.DivisionId!.Value].LeagueId))
            {
                var seasonsByDivision = new List<DivisionSeason>();
                var competitionAt = new Dictionary<int, CompetitionId>();
                foreach (var competition in league)
                {
                    var level = divisions[competition.DivisionId!.Value].Level;
                    var outcome = await competitions.GetOutcomeAsync(competition.Id, current.Id, cancellationToken).ConfigureAwait(false);
                    seasonsByDivision.Add(new DivisionSeason(level, nextEntries[competition.Id], outcome));
                    competitionAt[level] = competition.Id;
                }

                foreach (var (level, clubs) in SeasonTransition.NextEntries(seasonsByDivision))
                {
                    nextEntries[competitionAt[level]] = [.. clubs];
                }
            }

            // Each league keeps the day of the season it started on, unless the career started part-way through the season
            // (imported standings, docs/SEASON_LIFECYCLE.md §8): then the next season starts as its rules say.
            IReadOnlyList<Fixture> fixtures = career.StartDate > current.StartDate
                ? []
                : await Repo<Fixture, FixtureId>(s).ListAsync(f => f.SeasonId == current.Id && f.Stage == FixtureStage.RegularSeason, cancellationToken).ConfigureAwait(false);
            foreach (var group in fixtures.GroupBy(f => f.CompetitionId))
            {
                firstRoundOffsets[group.Key] = group.Min(f => f.Date).DayNumber - current.StartDate.DayNumber;
            }
        }

        foreach (var (competitionId, clubs) in nextEntries.OrderBy(e => e.Key.Value))
        {
            var entered = await EntriesAsync(competitionId, next.Id, cancellationToken).ConfigureAwait(false);
            if (entered == 0)
            {
                await competitions.RegisterClubsAsync(competitionId, next.Id, clubs, cancellationToken).ConfigureAwait(false);
            }
        }

        // International competitions qualify their clubs from the season just finished.
        await competitions.QualifyAsync(next.Id, cancellationToken).ConfigureAwait(false);
        await ScheduleLeaguesAsync(next.Id, id => next.StartDate.AddDays(firstRoundOffsets.GetValueOrDefault(id)), cancellationToken).ConfigureAwait(false);
        await management.SetObjectivesAsync(next.Id, cancellationToken).ConfigureAwait(false);
        await finances.PlanBudgetsAsync(next.Id, objectivesMet, cancellationToken).ConfigureAwait(false);
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            var stored = (await Repo<Career, CareerId>(s).FindAsync(career.Id, cancellationToken).ConfigureAwait(false))!;
            stored.StartSeason(next.Id);
            await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            career = stored;
        }

        await news.ProcessSeasonStartAsync(next.Id, career.ClubId, career.CurrentDate, cancellationToken).ConfigureAwait(false);
        return await StateAsync(career, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ClubSeasonRecord>> GetClubHistoryAsync(ClubId clubId, CancellationToken cancellationToken = default)
    {
        List<(Season Season, Competition Competition)> seasons;
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            var entries = await Repo<CompetitionParticipant, CompetitionParticipantId>(s).ListAsync(p => p.ClubId == clubId, cancellationToken).ConfigureAwait(false);
            var all = (await Repo<Season, SeasonId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(x => x.Id);
            var leagues = (await Repo<Competition, CompetitionId>(s).ListAsync(c => c.Type == CompetitionType.League, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id);
            seasons =
            [
                .. entries.Where(e => leagues.ContainsKey(e.CompetitionId) && all.ContainsKey(e.SeasonId))
                    .Select(e => (all[e.SeasonId], leagues[e.CompetitionId]))
                    .OrderBy(e => e.Item1.StartDate),
            ];
        }

        var records = new List<ClubSeasonRecord>();
        foreach (var (season, competition) in seasons)
        {
            var phase = await competitions.GetPhaseAsync(competition.Id, season.Id, cancellationToken).ConfigureAwait(false);
            if (phase == CompetitionPhase.Registration)
            {
                continue;
            }

            var row = (await competitions.GetStandingsAsync(competition.Id, season.Id, cancellationToken).ConfigureAwait(false)).Single(r => r.ClubId == clubId);
            var outcome = phase == CompetitionPhase.Completed
                ? await competitions.GetOutcomeAsync(competition.Id, season.Id, cancellationToken).ConfigureAwait(false)
                : null;
            records.Add(new ClubSeasonRecord(
                season,
                competition,
                row.Position,
                row.Won,
                row.Lost,
                phase,
                outcome?.Champion == clubId,
                outcome?.Promoted.Contains(clubId) == true,
                outcome?.Relegated.Contains(clubId) == true));
        }

        return records;
    }

    private async Task<SeasonReview> ReviewAsync(Career career, SeasonId seasonId, CancellationToken cancellationToken)
    {
        Season season;
        IReadOnlyList<Competition> leagues;
        Dictionary<ClubId, Club> clubs;
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            season = (await Repo<Season, SeasonId>(s).FindAsync(seasonId, cancellationToken).ConfigureAwait(false))!;
            leagues = [.. (await SeasonCompetitionsAsync(s, seasonId, cancellationToken).ConfigureAwait(false)).Values.OrderBy(c => c.Type).ThenBy(c => c.Name)];
            clubs = (await Repo<Club, ClubId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id);
        }

        var reviews = new List<CompetitionReview>();
        foreach (var competition in leagues)
        {
            if (competition.Type == CompetitionType.Cup)
            {
                // A cup counts once it has been played; its winner and finalist, no table or objectives.
                if (await competitions.GetPhaseAsync(competition.Id, seasonId, cancellationToken).ConfigureAwait(false) == CompetitionPhase.Completed)
                {
                    var cup = await competitions.GetOutcomeAsync(competition.Id, seasonId, cancellationToken).ConfigureAwait(false);
                    reviews.Add(new CompetitionReview(competition, clubs.TryGetValue(cup.Champion, out var w) ? w.Name : "?", [], [], null, []));
                }

                continue;
            }

            var outcome = await competitions.GetOutcomeAsync(competition.Id, seasonId, cancellationToken).ConfigureAwait(false);
            var table = await competitions.GetStandingsAsync(competition.Id, seasonId, cancellationToken).ConfigureAwait(false);
            string Name(ClubId id) => clubs.TryGetValue(id, out var club) ? club.Name : "?";
            var rules = competition.ParseRules();
            int[] playoffPlaces = rules.Playoffs is { } p ? [.. Enumerable.Range(p.FromPosition, p.LastQualifyingPosition - p.FromPosition + 1)] : [];
            var objectives = table.Where(r => clubs.ContainsKey(r.ClubId)).Select(r =>
            {
                var club = clubs[r.ClubId];
                var finish = new SeasonFinish(r.Position, table.Count, outcome.Champion == r.ClubId, outcome.Promoted.Contains(r.ClubId), outcome.Relegated.Contains(r.ClubId), playoffPlaces);
                return new ObjectiveResult(club, r.Position, club.BoardExpectation, SeasonObjectives.IsMet(club.BoardExpectation, finish));
            });
            reviews.Add(new CompetitionReview(
                competition,
                Name(outcome.Champion),
                [.. outcome.Promoted.Select(Name)],
                [.. outcome.Relegated.Select(Name)],
                table.FirstOrDefault(r => r.ClubId == career.ClubId)?.Position,
                [.. objectives]));
        }

        return new SeasonReview(season, reviews);
    }

    private async Task<CareerState> StateAsync(Career career, CancellationToken cancellationToken)
    {
        Club club;
        Season season;
        IReadOnlyList<Competition> leagues;
        HashSet<CompetitionId> entered;
        FixtureLine? next = null;
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            club = (await Repo<Club, ClubId>(s).FindAsync(career.ClubId, cancellationToken).ConfigureAwait(false))!;
            season = (await Repo<Season, SeasonId>(s).FindAsync(career.SeasonId, cancellationToken).ConfigureAwait(false))!;
            leagues = [.. (await SeasonCompetitionsAsync(s, career.SeasonId, cancellationToken).ConfigureAwait(false)).Values.OrderBy(c => c.Type).ThenBy(c => c.Name)];
            entered = [.. (await Repo<CompetitionParticipant, CompetitionParticipantId>(s)
                    .ListAsync(p => p.SeasonId == career.SeasonId && p.ClubId == career.ClubId, cancellationToken).ConfigureAwait(false))
                .Select(p => p.CompetitionId)];
            var unplayed = await UnplayedFixturesAsync(s, career.SeasonId, cancellationToken).ConfigureAwait(false);
            if (unplayed.Where(f => IsClubFixture(f, career.ClubId)).OrderBy(f => f.Date).FirstOrDefault() is { } fixture)
            {
                var clubs = Repo<Club, ClubId>(s);
                var home = (await clubs.FindAsync(fixture.HomeClubId, cancellationToken).ConfigureAwait(false))?.Name ?? "?";
                var away = (await clubs.FindAsync(fixture.AwayClubId, cancellationToken).ConfigureAwait(false))?.Name ?? "?";
                next = new FixtureLine(fixture, home, away, null);
            }
        }

        var statuses = new List<CareerCompetition>();
        foreach (var competition in leagues)
        {
            var phase = await competitions.GetPhaseAsync(competition.Id, career.SeasonId, cancellationToken).ConfigureAwait(false);
            if (phase != CompetitionPhase.Registration)
            {
                statuses.Add(new CareerCompetition(competition, phase, entered.Contains(competition.Id)));
            }
        }

        return new CareerState(career, club, season, statuses, next);
    }

    /// <summary>Generates the regular season of every league competition of the season that has entries but no schedule.</summary>
    /// <summary>
    /// Schedules the season from standings at a date: the leagues in the file resume with their remaining rounds the
    /// next day, the others start from scratch then at the earliest. Nothing is stored when a name does not match.
    /// </summary>
    private async Task ResumeFromStandingsAsync(Season season, StartingStandings standings, CancellationToken cancellationToken)
    {
        if (standings.Date < season.StartDate || standings.Date >= season.EndDate)
        {
            throw new DomainValidationException($"The standings date {standings.Date:yyyy-MM-dd} is not within season {season.Name} ({season.StartDate:yyyy-MM-dd} to {season.EndDate:yyyy-MM-dd}).");
        }

        IReadOnlyDictionary<CompetitionId, Competition> leagues;
        var records = new Dictionary<CompetitionId, Dictionary<ClubId, OpeningRecord>>();
        using (var scope = scopes.CreateScope())
        {
            var s = scope.ServiceProvider;
            leagues = await LeagueCompetitionsAsync(s, season.Id, cancellationToken).ConfigureAwait(false);
            var entries = await Repo<CompetitionParticipant, CompetitionParticipantId>(s).ListAsync(p => p.SeasonId == season.Id, cancellationToken).ConfigureAwait(false);
            var clubs = (await Repo<Club, ClubId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id);
            static bool Named(string name, string shortName, string text) =>
                string.Equals(name, text.Trim(), StringComparison.OrdinalIgnoreCase) || string.Equals(shortName, text.Trim(), StringComparison.OrdinalIgnoreCase);

            var problems = new List<string>();
            foreach (var row in standings.Rows)
            {
                if (leagues.Values.FirstOrDefault(c => Named(c.Name, c.ShortName, row.Competition)) is not { } league)
                {
                    problems.Add($"'{row.Competition}' is not a league of season {season.Name}.");
                    continue;
                }

                var club = entries.Where(p => p.CompetitionId == league.Id && clubs.ContainsKey(p.ClubId))
                    .Select(p => clubs[p.ClubId])
                    .FirstOrDefault(c => Named(c.Name, c.ShortName, row.Club));
                if (club is null)
                {
                    problems.Add($"'{row.Club}' does not play in {league.Name}.");
                }
                else if (!(records.TryGetValue(league.Id, out var table) ? table : records[league.Id] = []).TryAdd(club.Id, new OpeningRecord(row.Won, row.Lost, row.PointsFor, row.PointsAgainst)))
                {
                    problems.Add($"{club.Name} is listed twice in {league.Name}.");
                }
            }

            if (problems.Count > 0)
            {
                throw new DomainValidationException($"The standings file does not match the database: {string.Join(" ", problems.Take(8))}{(problems.Count > 8 ? $" (and {problems.Count - 8} more)" : string.Empty)}");
            }
        }

        var resume = standings.Date.AddDays(1);
        foreach (var (league, table) in records.OrderBy(r => r.Key.Value))
        {
            await competitions.ResumeFromStandingsAsync(league, season.Id, table, resume, cancellationToken).ConfigureAwait(false);
        }

        await ScheduleLeaguesAsync(
            season.Id,
            id =>
            {
                var start = season.StartDate.AddDays(leagues[id].ParseRules().RegularSeason.StartOffsetDays);
                return start > resume ? start : resume;
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task ScheduleLeaguesAsync(SeasonId seasonId, Func<CompetitionId, DateOnly>? firstRound, CancellationToken cancellationToken)
    {
        IReadOnlyList<Competition> leagues;
        using (var scope = scopes.CreateScope())
        {
            leagues = [.. (await LeagueCompetitionsAsync(scope.ServiceProvider, seasonId, cancellationToken).ConfigureAwait(false)).Values];
        }

        foreach (var competition in leagues.OrderBy(c => c.Id.Value))
        {
            if (await competitions.GetPhaseAsync(competition.Id, seasonId, cancellationToken).ConfigureAwait(false) == CompetitionPhase.Registration)
            {
                await competitions.GenerateScheduleAsync(competition.Id, seasonId, firstRound?.Invoke(competition.Id), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Closes the game day <paramref name="today"/>: books its money (docs/FINANCES.md §2) and moves the date on, in one transaction.</summary>
    private async Task<FinanceDay> MoveCareerAsync(CareerId careerId, DateOnly today, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var career = (await Repo<Career, CareerId>(s).FindAsync(careerId, cancellationToken).ConfigureAwait(false))!;
        var money = await FinanceService.BookDayAsync(s, financeModel, today, cancellationToken).ConfigureAwait(false);
        career.MoveTo(today.AddDays(1));
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        clock.Set(career.CurrentDate);
        return money;
    }

    private async Task<int> EntriesAsync(CompetitionId competitionId, SeasonId seasonId, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        return (await Repo<CompetitionParticipant, CompetitionParticipantId>(scope.ServiceProvider)
            .ListAsync(p => p.CompetitionId == competitionId && p.SeasonId == seasonId, cancellationToken).ConfigureAwait(false)).Count;
    }

    private async Task<Career?> FindCareerAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        return (await Repo<Career, CareerId>(scope.ServiceProvider).ListAsync(null, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    private async Task<Career> RequireCareerAsync(CancellationToken cancellationToken) =>
        await FindCareerAsync(cancellationToken).ConfigureAwait(false)
        ?? throw new DomainValidationException("No career has been started.");

    private static bool IsClubFixture(Fixture fixture, ClubId clubId) => fixture.HomeClubId == clubId || fixture.AwayClubId == clubId;

    /// <summary>The earliest season with clubs entered in a league competition whose leagues are not all finished.</summary>
    private static async Task<Season?> FirstLeagueSeasonAsync(IServiceProvider s, CancellationToken cancellationToken)
    {
        foreach (var season in (await Repo<Season, SeasonId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).OrderBy(x => x.StartDate))
        {
            var leagues = await LeagueCompetitionsAsync(s, season.Id, cancellationToken).ConfigureAwait(false);
            if (leagues.Count == 0)
            {
                continue;
            }

            var fixtures = await Repo<Fixture, FixtureId>(s).ListAsync(f => f.SeasonId == season.Id, cancellationToken).ConfigureAwait(false);
            if (fixtures.Count == 0 || (await UnplayedFixturesAsync(s, season.Id, cancellationToken).ConfigureAwait(false)).Count > 0)
            {
                return season;
            }
        }

        return null;
    }

    /// <summary>
    /// Competitions the calendar runs in the season: leagues and cups with clubs entered, and cups that qualify
    /// their clubs from a league table (drawn once the qualification is decided).
    /// </summary>
    private static async Task<IReadOnlyDictionary<CompetitionId, Competition>> SeasonCompetitionsAsync(IServiceProvider s, SeasonId seasonId, CancellationToken cancellationToken)
    {
        var ids = (await Repo<CompetitionParticipant, CompetitionParticipantId>(s).ListAsync(p => p.SeasonId == seasonId, cancellationToken).ConfigureAwait(false))
            .Select(p => p.CompetitionId)
            .ToHashSet();
        return (await Repo<Competition, CompetitionId>(s).ListAsync(c => c.Type == CompetitionType.League || c.Type == CompetitionType.Cup, cancellationToken).ConfigureAwait(false))
            .Where(c => c.Type == CompetitionType.League ? ids.Contains(c.Id) : c.ParseRules().Cup is { } cup && (ids.Contains(c.Id) || cup.Qualification is not null))
            .ToDictionary(c => c.Id);
    }

    /// <summary>League competitions with clubs entered in the season.</summary>
    private static async Task<IReadOnlyDictionary<CompetitionId, Competition>> LeagueCompetitionsAsync(IServiceProvider s, SeasonId seasonId, CancellationToken cancellationToken)
    {
        var ids = (await Repo<CompetitionParticipant, CompetitionParticipantId>(s).ListAsync(p => p.SeasonId == seasonId, cancellationToken).ConfigureAwait(false))
            .Select(p => p.CompetitionId)
            .ToHashSet();
        return (await Repo<Competition, CompetitionId>(s).ListAsync(c => c.Type == CompetitionType.League, cancellationToken).ConfigureAwait(false))
            .Where(c => ids.Contains(c.Id))
            .ToDictionary(c => c.Id);
    }

    private static async Task<List<Fixture>> UnplayedFixturesAsync(IServiceProvider s, SeasonId seasonId, CancellationToken cancellationToken)
    {
        // Read-only (game-day setup and career state): the season's fixtures and results are not tracked.
        var fixtures = await Repo<Fixture, FixtureId>(s).ListUntrackedAsync(f => f.SeasonId == seasonId, cancellationToken).ConfigureAwait(false);
        var ids = fixtures.Select(f => f.Id).ToList();
        var played = (await Repo<Match, MatchId>(s).ListUntrackedAsync(m => ids.Contains(m.FixtureId), cancellationToken).ConfigureAwait(false))
            .Select(m => m.FixtureId)
            .ToHashSet();
        return [.. fixtures.Where(f => !played.Contains(f.Id))];
    }

    private static IRepository<TEntity, TId> Repo<TEntity, TId>(IServiceProvider services)
        where TEntity : Entity<TId>
        where TId : struct, IEntityId<TId> =>
        services.GetRequiredService<IRepository<TEntity, TId>>();
}
