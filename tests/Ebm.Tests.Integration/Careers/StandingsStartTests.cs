using System.Reflection;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Competitions;
using Ebm.Domain.Contracts;
using Ebm.Domain.Matches;
using Ebm.Domain.Players;
using Ebm.Domain.Seasons;
using Ebm.Services.Careers;
using Ebm.Services.Competitions;
using Ebm.Services.Editing;
using Ebm.Services.Import;
using Ebm.Tests.Integration.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Tests.Integration.Careers;

/// <summary>A career started part-way through the season from imported standings (docs/SEASON_LIFECYCLE.md §8).</summary>
public sealed class StandingsStartTests : IAsyncLifetime
{
    private static readonly string SampleFolder = Path.Combine(
        typeof(StandingsStartTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepositoryDataPath").Value!,
        "sample");

    private static readonly DateOnly Date = new(2027, 1, 10);

    private TestDatabase _db = null!;

    private ICareerService Careers => _db.Services.GetRequiredService<ICareerService>();

    public async Task InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync();
        var report = await _db.Services.GetRequiredService<IDataImportService>()
            .ImportAsync([Path.Combine(SampleFolder, "italy-sample.json"), Path.Combine(SampleFolder, "italy-squads.json")], new ImportOptions());
        Assert.True(report.Committed);
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    /// <summary>Serie A (8 clubs, 14 rounds) after 6 games each: 6-0 down to 0-6, 10 points per win in the difference.</summary>
    private async Task<(StartingStandings Standings, List<Club> Clubs)> SerieAAsync()
    {
        var serieA = (await _db.ReadAsync(s => s.Repo<Competition, CompetitionId>().ListAsync(c => c.ShortName == "SA"))).Single();
        var ids = (await _db.ReadAsync(s => s.Repo<CompetitionParticipant, CompetitionParticipantId>().ListAsync(p => p.CompetitionId == serieA.Id)))
            .Select(p => p.ClubId).ToHashSet();
        var clubs = (await _db.ReadAsync(s => s.Repo<Club, ClubId>().ListAsync(c => ids.Contains(c.Id)))).OrderBy(c => c.Name).ToList();
        int[] wins = [6, 5, 4, 3, 3, 2, 1, 0];
        var rows = clubs.Select((c, i) => new StartingStanding("Serie A", c.Name.ToUpperInvariant(), wins[i], 6 - wins[i], 480 + (wins[i] * 10), 480 + ((6 - wins[i]) * 10))).ToList();
        return (new StartingStandings(Date, rows), clubs);
    }

    [Fact]
    public async Task The_career_resumes_the_season_with_the_imported_table_and_the_remaining_rounds()
    {
        var (standings, clubs) = await SerieAAsync();

        var state = await Careers.StartAsync(clubs[0].Id, "Test Manager", standings);

        Assert.Equal(Date, state.Today);
        var serieA = state.Competitions.Single(c => c.Competition.ShortName == "SA").Competition;
        var serieA2 = state.Competitions.Single(c => c.Competition.ShortName == "SA2").Competition;
        var fixtures = await _db.ReadAsync(s => s.Repo<Fixture, FixtureId>().ListAsync(f => f.SeasonId == state.Season.Id));
        var a = fixtures.Where(f => f.CompetitionId == serieA.Id).ToList();
        Assert.Equal(8 * 4, a.Count); // rounds 7 to 14
        Assert.Equal((7, Date.AddDays(1)), (a.Min(f => f.Round), a.Min(f => f.Date)));
        Assert.All(clubs, c => Assert.Equal(8, a.Count(f => f.HomeClubId == c.Id || f.AwayClubId == c.Id)));
        Assert.Equal(Date.AddDays(1), fixtures.Where(f => f.CompetitionId == serieA2.Id).Min(f => f.Date)); // starts from scratch
        Assert.Equal(30, fixtures.Count(f => f.CompetitionId == serieA2.Id));

        var table = await _db.Services.GetRequiredService<ICompetitionService>().GetStandingsAsync(serieA.Id, state.Season.Id);
        Assert.Equal(clubs[0].Id, table[0].ClubId);
        Assert.Equal((6, 6, 0, 540, 480, 12), (table[0].Played, table[0].Won, table[0].Lost, table[0].PointsFor, table[0].PointsAgainst, table[0].Points));
        Assert.Equal(clubs[7].Id, table[^1].ClubId);

        // The next game counts on top of the imported record (the day's other games are played when the day closes).
        var report = await Careers.ContinueAsync();
        Assert.Equal(CalendarStop.UserMatch, report.StoppedBecause);
        await Careers.PlayUserMatchAsync();
        table = await _db.Services.GetRequiredService<ICompetitionService>().GetStandingsAsync(serieA.Id, state.Season.Id);
        Assert.Equal(7, table.Single(r => r.ClubId == clubs[0].Id).Played);
    }

    [Fact]
    public async Task A_file_that_does_not_match_the_database_starts_nothing()
    {
        var (standings, clubs) = await SerieAAsync();
        var wrong = standings with { Rows = [.. standings.Rows.Skip(1), standings.Rows[0] with { Club = "Nobody" }] };

        var error = await Assert.ThrowsAsync<DomainValidationException>(() => Careers.StartAsync(clubs[0].Id, "Test Manager", wrong));

        Assert.Contains("Nobody", error.Message);
        Assert.Null(await Careers.LoadAsync());
        Assert.Empty(await _db.ReadAsync(s => s.Repo<Fixture, FixtureId>().ListAsync()));
        await Assert.ThrowsAsync<DomainValidationException>(() => Careers.StartAsync(clubs[0].Id, "Test Manager", standings with { Date = new DateOnly(2026, 9, 1) }));
    }

    [Fact]
    public async Task Cup_games_dated_before_the_start_are_played_so_nothing_is_left_in_the_past()
    {
        var editor = _db.Services.GetRequiredService<IDatabaseEditor>();
        var cup = (await editor.LoadAsync()).Competitions.Single(c => c.Type == CompetitionType.Cup);
        await editor.SaveCompetitionAsync(new CompetitionDraft(cup.Id, cup.Name, cup.ShortName, cup.Type, cup.CountryId, null,
            """{"cup":{"startOffsetDays":30,"rounds":[{"name":"First round"},{"name":"Quarter-finals"},{"name":"Semi-finals"},{"name":"Final"}]}}"""));
        var season = (await _db.ReadAsync(s => s.Repo<Season, SeasonId>().ListAsync())).Single();
        var entries = await _db.ReadAsync(s => s.Repo<CompetitionParticipant, CompetitionParticipantId>().ListAsync());
        await _db.Services.GetRequiredService<ICompetitionService>().RegisterClubsAsync(cup.Id, season.Id, [.. entries.Select(p => p.ClubId).Distinct()]);
        var (standings, clubs) = await SerieAAsync();

        var state = await Careers.StartAsync(clubs[0].Id, "Test Manager", standings);

        var fixtures = await _db.ReadAsync(s => s.Repo<Fixture, FixtureId>().ListAsync());
        var played = (await _db.ReadAsync(s => s.Repo<Match, MatchId>().ListAsync())).Select(m => m.FixtureId).ToHashSet();
        Assert.Contains(fixtures, f => f.CompetitionId == cup.Id && f.Date < Date && played.Contains(f.Id));
        Assert.DoesNotContain(fixtures, f => f.Date < Date && !played.Contains(f.Id));
        Assert.False(state.MatchToday);
        Assert.True(state.NextFixture!.Fixture.Date > Date);
    }

    [Fact]
    public async Task The_next_season_starts_as_the_rules_say_not_on_the_day_the_career_started()
    {
        var (standings, clubs) = await SerieAAsync();
        await Careers.StartAsync(clubs[0].Id, "Test Manager", standings);
        while (true)
        {
            var report = await Careers.ContinueAsync();
            if (report.StoppedBecause == CalendarStop.SeasonComplete || (await Careers.LoadAsync())!.SeasonComplete)
            {
                break;
            }

            await Careers.PlayUserMatchAsync();
        }

        var next = await Careers.StartNextSeasonAsync();

        var fixtures = await _db.ReadAsync(s => s.Repo<Fixture, FixtureId>().ListAsync(f => f.SeasonId == next.Season.Id));
        Assert.Equal(next.Season.StartDate, fixtures.Min(f => f.Date));
        var entries = await _db.ReadAsync(s => s.Repo<CompetitionParticipant, CompetitionParticipantId>().ListAsync(p => p.SeasonId == next.Season.Id));
        Assert.All(entries, e => Assert.Null(e.Opening)); // the imported records were for the first season only
        foreach (var league in next.Competitions)
        {
            Assert.All(await _db.Services.GetRequiredService<ICompetitionService>().GetStandingsAsync(league.Competition.Id, next.Season.Id), r => Assert.Equal(0, r.Played));
        }
    }

    [Fact]
    public async Task Skipping_stored_roster_moves_drops_later_signings_and_keeps_departing_players_until_the_season_ends()
    {
        var (_, clubs) = await SerieAAsync();
        var season = (await _db.ReadAsync(s => s.Repo<Season, SeasonId>().ListAsync())).MinBy(x => x.StartDate)!;
        var signed = (await _db.ReadAsync(s => s.Repo<Contract, ContractId>().ListAsync(c => c.PlayerId != null))).Select(c => c.PlayerId!.Value).ToHashSet();
        var free = (await _db.ReadAsync(s => s.Repo<Player, PlayerId>().ListAsync())).Where(p => !signed.Contains(p.Id)).Take(2).ToList();
        Assert.Equal(2, free.Count);
        var signing = Contract.ForPlayer(ContractId.New(), clubs[1].Id, free[0].Id, season.StartDate.AddDays(30), season.EndDate, 50_000);
        var leaving = Contract.ForPlayer(ContractId.New(), clubs[2].Id, free[1].Id, season.StartDate.AddDays(-60), season.StartDate.AddDays(30), 50_000);
        await _db.WriteAsync(s =>
        {
            s.Repo<Contract, ContractId>().Add(signing);
            s.Repo<Contract, ContractId>().Add(leaving);
        });

        await Careers.StartAsync(clubs[0].Id, "Test Manager", null, skipStoredRosterMoves: true);

        var left = await _db.ReadAsync(s => s.Repo<Contract, ContractId>().ListAsync(c => c.Id == signing.Id || c.Id == leaving.Id));
        Assert.Equal((leaving.Id, season.EndDate), (Assert.Single(left).Id, left[0].EndDate));
    }
}
