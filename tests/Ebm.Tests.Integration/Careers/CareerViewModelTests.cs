using System.Reflection;
using Ebm.Desktop.ViewModels.Careers;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Domain.Competitions;
using Ebm.Domain.Seasons;
using Ebm.Services.Careers;
using Ebm.Services.Competitions;
using Ebm.Services.Editing;
using Ebm.Services.Import;
using Ebm.Services.Inbox;
using Ebm.Services.Matches;
using Ebm.Domain.Clubs;
using Ebm.Tests.Integration.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Tests.Integration.Careers;

/// <summary>The career screen drives the career service: start, continue to a match day, play, standings.</summary>
public sealed class CareerViewModelTests
{
    [Fact]
    public async Task Career_screen_starts_a_career_and_plays_through_the_calendar()
    {
        await using var db = await TestDatabase.CreateAsync();
        var data = typeof(CareerViewModelTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepositoryDataPath").Value!;
        await db.Services.GetRequiredService<IDataImportService>().ImportAsync(
            [Path.Combine(data, "sample", "italy-sample.json"), Path.Combine(data, "sample", "italy-squads.json")], new ImportOptions());
        var lookups = new EditorLookups();
        lookups.Refresh(await db.Services.GetRequiredService<IDatabaseEditor>().LoadAsync());
        CareerViewModel vm = null!;
        vm = new CareerViewModel(db.Services.GetRequiredService<ICareerService>(), db.Services.GetRequiredService<ICompetitionService>(), lookups, () => vm.RefreshAsync());
        await vm.RefreshAsync();
        Assert.True(vm.NoCareer);
        Assert.Equal(14, vm.ClubOptions.Count);

        vm.SelectedClub = vm.ClubOptions.Single(o => o.Club.Name == "Vela Trieste");
        await vm.StartCareerCommand.ExecuteAsync(null);
        Assert.True(vm.HasCareer);
        Assert.Equal("Serie A2", vm.SelectedCompetition!.Competition.Name);
        Assert.Equal(6, vm.Standings.Count);

        await vm.ContinueCommand.ExecuteAsync(null);
        Assert.False(vm.IsError, vm.Message);
        Assert.StartsWith("Today:", vm.NextMatch, StringComparison.Ordinal);
        await vm.PlayMatchCommand.ExecuteAsync(null);
        Assert.StartsWith("Final:", vm.Message, StringComparison.Ordinal);
        Assert.Contains(vm.Standings, s => s.IsUser && s.Played == 1);
        await vm.StartNextSeasonCommand.ExecuteAsync(null);
        Assert.True(vm.IsError);
        await vm.AdvanceDayCommand.ExecuteAsync(null);
        Assert.Equal(6, vm.News.Count(n => n.Text.StartsWith("Serie A", StringComparison.Ordinal))); // results: the other two Serie A2 games and the four Serie A games
    }

    [Fact]
    public async Task Career_setup_loads_the_dataset_and_starts_from_a_standings_template()
    {
        await using var db = await TestDatabase.CreateAsync();
        var data = typeof(CareerViewModelTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepositoryDataPath").Value!;
        var importer = db.Services.GetRequiredService<IDataImportService>();
        var lookups = new EditorLookups();
        var date = new DateOnly(2027, 1, 10);
        CareerViewModel vm = null!;
        StartingStandings Template(string _)
        {
            // Every Serie A2 club at 0-0: the league starts from scratch on the day after the date.
            return new StartingStandings(date, [.. vm.ClubOptions.Where(o => o.Competition == "Serie A2").Select(o => new StartingStanding("Serie A2", o.Club.Name, 0, 0, 0, 0))]);
        }

        vm = new CareerViewModel(db.Services.GetRequiredService<ICareerService>(), db.Services.GetRequiredService<ICompetitionService>(), lookups, async () =>
        {
            lookups.Refresh(await db.Services.GetRequiredService<IDatabaseEditor>().LoadAsync());
            await vm.RefreshAsync();
        })
        {
            LoadRealLeagues = () => importer.ImportAsync([Path.Combine(data, "sample", "italy-sample.json"), Path.Combine(data, "sample", "italy-squads.json")], new ImportOptions()),
            StandingsTemplates = ["standings.csv"],
            ReadStandings = Template,
        };
        await vm.RefreshAsync();
        Assert.Empty(vm.ClubOptions);
        Assert.Equal("Use the real leagues 2026-27", vm.RealLeaguesLabel);

        await vm.UseRealLeaguesCommand.ExecuteAsync(null);
        Assert.False(vm.IsError, vm.Message);
        Assert.Equal(14, vm.ClubOptions.Count);
        Assert.Equal(2, vm.StandingsOptions.Count);
        Assert.Null(vm.StartingStandings);

        vm.SelectedStandings = vm.StandingsOptions[1];
        vm.SkipStoredRosterMoves = true;
        await vm.StartCareerCommand.ExecuteAsync(null);
        Assert.False(vm.IsError, vm.Message);
        Assert.Equal(date, vm.State!.Today);
    }

    [Fact]
    public async Task A_career_locks_every_tab_on_its_club_and_competitions()
    {
        await using var db = await TestDatabase.CreateAsync();
        var data = typeof(CareerViewModelTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepositoryDataPath").Value!;
        await db.Services.GetRequiredService<IDataImportService>().ImportAsync(
            [Path.Combine(data, "sample", "italy-sample.json"), Path.Combine(data, "sample", "italy-squads.json")], new ImportOptions());
        var editor = new DatabaseEditorViewModel(
            db.Services.GetRequiredService<IDatabaseEditor>(),
            db.Services.GetRequiredService<IDataImportService>(),
            new NoFiles(),
            db.Services.GetRequiredService<Ebm.Services.Players.IPlayerProfileService>(),
            db.Services.GetRequiredService<Ebm.Services.Clubs.IClubService>(),
            db.Services.GetRequiredService<Ebm.Services.Contracts.IContractService>(),
            db.Services.GetRequiredService<Ebm.Services.Transfers.ITransferService>(),
            db.Services.GetRequiredService<Ebm.Services.Tactics.ITacticsService>(),
            db.Services.GetRequiredService<IMatchService>(),
            db.Services.GetRequiredService<ICompetitionService>(),
            db.Services.GetRequiredService<ICareerService>(),
            finances: db.Services.GetRequiredService<Ebm.Services.Finances.IFinanceService>());
        await editor.ReloadAsync();
        Assert.False(editor.IsCareerActive);
        Assert.True(editor.Matches.CompetitionSeasons.Count >= 2);

        var career = editor.Career!;
        career.SelectedClub = career.ClubOptions.Single(o => o.Club.Name == "Vela Trieste");
        await career.StartCareerCommand.ExecuteAsync(null);

        var club = career.State!.Club.Id;
        Assert.True(editor.IsCareerActive);
        Assert.Equal(club, editor.LockedClubId);
        Assert.False(editor.UnlockClubCommand.CanExecute(null));
        Assert.Equal(club, editor.Squad.ClubId);
        Assert.Equal(club, editor.Finances!.ClubId);
        Assert.Equal(club, editor.TransferMarket.ClubId);
        Assert.Equal("Serie A2", Assert.Single(editor.Matches.CompetitionSeasons).Competition.Name);
        editor.Matches.ShowAllCompetitions = true;
        await editor.Matches.RefreshAsync();
        Assert.True(editor.Matches.CompetitionSeasons.Count >= 2);
    }

    private sealed class NoFiles : Ebm.Desktop.Startup.IFilePicker
    {
        public IReadOnlyList<string>? PickImportFiles() => null;
    }

    [Fact]
    public async Task The_inbox_offers_to_play_or_simulate_the_game_of_the_day()
    {
        await using var db = await TestDatabase.CreateAsync();
        var data = typeof(CareerViewModelTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepositoryDataPath").Value!;
        await db.Services.GetRequiredService<IDataImportService>().ImportAsync(
            [Path.Combine(data, "sample", "italy-sample.json"), Path.Combine(data, "sample", "italy-squads.json")], new ImportOptions());
        var lookups = new EditorLookups();
        lookups.Refresh(await db.Services.GetRequiredService<IDatabaseEditor>().LoadAsync());
        (FixtureLine Fixture, ClubId Club)? live = null;
        Screen? opened = null;
        CareerViewModel vm = null!;
        vm = new CareerViewModel(db.Services.GetRequiredService<ICareerService>(), db.Services.GetRequiredService<ICompetitionService>(), lookups, () => vm.RefreshAsync())
        {
            Inbox = db.Services.GetRequiredService<IInboxService>(),
            Navigate = s => opened = s,
            PlayLive = (f, c) =>
            {
                live = (f, c);
                return Task.CompletedTask;
            },
        };
        await vm.RefreshAsync();
        vm.SelectedClub = vm.ClubOptions.Single(o => o.Club.Name == "Vela Trieste");
        await vm.StartCareerCommand.ExecuteAsync(null);
        await vm.ContinueCommand.ExecuteAsync(null);

        var card = vm.InboxCards[0];
        Assert.True(card.IsMatch);
        await vm.InboxActionCommand.ExecuteAsync(card.Buttons.Single(b => b.Action == InboxAction.PlayLive));
        Assert.Equal(vm.State!.Club.Id, live!.Value.Club);
        Assert.Equal(vm.State.NextFixture!.Fixture.Id, live.Value.Fixture.Fixture.Id);
        await vm.InboxActionCommand.ExecuteAsync(card.Buttons.Single(b => b.Action == InboxAction.OpenTactics));
        Assert.Equal(Screen.Tactics, opened);

        await vm.InboxActionCommand.ExecuteAsync(card.Buttons.Single(b => b.Action == InboxAction.Simulate));
        Assert.StartsWith("Final:", vm.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(vm.InboxCards, c => c.IsMatch);

        var other = vm.InboxCards.FirstOrDefault();
        if (other is not null)
        {
            vm.DismissInboxCommand.Execute(other);
            await vm.RefreshAsync();
            Assert.DoesNotContain(vm.InboxCards, c => c.Item.Key == other.Item.Key);
        }
    }

    [Fact]
    public async Task Career_screen_shows_a_cup_draw_with_its_byes_and_ties()
    {
        await using var db = await TestDatabase.CreateAsync();
        var data = typeof(CareerViewModelTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepositoryDataPath").Value!;
        await db.Services.GetRequiredService<IDataImportService>().ImportAsync(
            [Path.Combine(data, "sample", "italy-sample.json"), Path.Combine(data, "sample", "italy-squads.json")], new ImportOptions());
        var editor = db.Services.GetRequiredService<IDatabaseEditor>();
        var snapshot = await editor.LoadAsync();
        var cup = snapshot.Competitions.Single(c => c.Type == CompetitionType.Cup);
        await editor.SaveCompetitionAsync(new CompetitionDraft(cup.Id, cup.Name, cup.ShortName, cup.Type, cup.CountryId, null,
            """{"cup":{"startOffsetDays":30,"rounds":[{"name":"First round"},{"name":"Quarter-finals"},{"name":"Semi-finals"},{"name":"Final"}]}}"""));
        var season = (await db.ReadAsync(s => s.Repo<Season, SeasonId>().ListAsync())).Single();
        var entries = await db.ReadAsync(s => s.Repo<CompetitionParticipant, CompetitionParticipantId>().ListAsync());
        var competitions = db.Services.GetRequiredService<ICompetitionService>();
        await competitions.RegisterClubsAsync(cup.Id, season.Id, [.. entries.Select(p => p.ClubId).Distinct()]);
        var lookups = new EditorLookups();
        lookups.Refresh(await editor.LoadAsync());
        CareerViewModel vm = null!;
        vm = new CareerViewModel(db.Services.GetRequiredService<ICareerService>(), competitions, lookups, () => vm.RefreshAsync());
        await vm.RefreshAsync();
        vm.SelectedClub = vm.ClubOptions.Single(o => o.Club.Name == "Vela Trieste");
        await vm.StartCareerCommand.ExecuteAsync(null);
        Assert.False(vm.HasCup);

        await vm.AdvanceDayCommand.ExecuteAsync(null);
        vm.SelectedCompetition = vm.CompetitionsList.Single(c => c.Competition.Id == cup.Id);
        await vm.RefreshAsync();

        Assert.True(vm.HasCup);
        Assert.Equal("Byes", vm.CupLines[0].Date);
        Assert.Equal(6, vm.CupLines.Count(l => l.Date == "First round"));
        Assert.Equal(("Winner", "To be decided"), (vm.CupLines[^1].Date, vm.CupLines[^1].Text));
        Assert.Empty(vm.Standings);
    }
}
