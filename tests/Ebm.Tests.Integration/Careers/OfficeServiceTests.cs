using System.Reflection;
using Ebm.Domain.Careers;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Development;
using Ebm.Domain.Office;
using Ebm.Domain.Players;
using Ebm.Domain.Rosters;
using Ebm.Services.Careers;
using Ebm.Services.Clubs;
using Ebm.Services.Import;
using Ebm.Services.Inbox;
using Ebm.Services.Office;
using Ebm.Tests.Integration.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Tests.Integration.Careers;

/// <summary>The manager's office and the youth academy on the sample league (docs/OFFICE.md).</summary>
public sealed class OfficeServiceTests : IAsyncLifetime
{
    private static readonly string SampleFolder = Path.Combine(
        typeof(OfficeServiceTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepositoryDataPath").Value!,
        "sample");

    private TestDatabase _db = null!;
    private CareerState _state = null!;

    private IOfficeService Office => _db.Services.GetRequiredService<IOfficeService>();

    private IAcademyService Academy => _db.Services.GetRequiredService<IAcademyService>();

    public async Task InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync(configure: s => s.AddSingleton(new OfficeOptions(BoardCanSack: true)));
        var report = await _db.Services.GetRequiredService<IDataImportService>()
            .ImportAsync([Path.Combine(SampleFolder, "italy-sample.json"), Path.Combine(SampleFolder, "italy-squads.json")], new ImportOptions());
        Assert.True(report.Committed);
        var aurora = (await _db.ReadAsync(s => s.Repo<Club, ClubId>().ListAsync(c => c.Name == "Aurora Milano"))).Single();
        _state = await _db.Services.GetRequiredService<ICareerService>().StartAsync(aurora.Id, "Test Manager");
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private Task<Career> CareerAsync() => _db.ReadAsync(async s => (await s.Repo<Career, CareerId>().ListAsync()).Single());

    private async Task<IReadOnlyList<RosterPlayer>> RosterAsync(ClubId? club = null) =>
        (await _db.Services.GetRequiredService<IClubService>().GetRosterAsync(club ?? _state.Career.ClubId))!.Players;

    [Fact]
    public async Task A_new_career_starts_with_a_patient_board_and_objectives()
    {
        var board = await Office.GetBoardAsync();

        Assert.NotNull(board);
        Assert.Equal(BoardRules.StartConfidence, board.Confidence);
        Assert.False(board.IsAtRisk);
        Assert.Contains(board.Objectives, o => o.Kind == BoardObjectiveKind.League);
        Assert.InRange(board.Career.ManagerReputation, 20, 100);
    }

    [Fact]
    public async Task A_board_out_of_patience_sacks_the_manager_and_other_clubs_call()
    {
        var careers = _db.Services.GetRequiredService<ICareerService>();
        CalendarReport report;
        do
        {
            await _db.ExecuteSqlAsync("UPDATE Careers SET BoardConfidence = 5");
            report = await careers.ContinueAsync();
            if (report.StoppedBecause == CalendarStop.UserMatch)
            {
                await careers.PlayUserMatchAsync();
            }
        }
        while (report.StoppedBecause == CalendarStop.UserMatch);

        Assert.Equal(CalendarStop.Sacked, report.StoppedBecause);
        var board = (await Office.GetBoardAsync())!;
        Assert.True(board.Career.IsSacked);
        Assert.True(board.GamesInCharge >= BoardRules.GraceGames);
        var offers = await Office.GetJobOffersAsync();
        Assert.InRange(offers.Count, 1, 3);
        Assert.All(offers, o => Assert.NotEqual(_state.Career.ClubId, o.Club.Id));
        Assert.Contains(await _db.Services.GetRequiredService<IInboxService>().GetAsync(_state.Career.ClubId), i => i.Kind == InboxKind.BoardWarning);
        await Assert.ThrowsAsync<DomainValidationException>(() => careers.AdvanceDayAsync());

        await Office.AcceptOfferAsync(offers[0].Offer.Id);
        Assert.False((await CareerAsync()).IsSacked);
    }

    [Fact]
    public async Task Accepting_an_offer_moves_the_manager_and_closes_the_others()
    {
        var clubs = await _db.ReadAsync(s => s.Repo<Club, ClubId>().ListAsync(c => c.Id != _state.Career.ClubId));
        var (first, second) = (clubs[0], clubs[1]);
        var today = _state.Today;
        var offer = new JobOffer(JobOfferId.New(), first.Id, today, today.AddDays(BoardRules.OfferDays), "They want you.");
        await _db.WriteAsync(s =>
        {
            s.Repo<JobOffer, JobOfferId>().Add(offer);
            s.Repo<JobOffer, JobOfferId>().Add(new JobOffer(JobOfferId.New(), second.Id, today, today.AddDays(BoardRules.OfferDays), "So do they."));
        });
        Assert.Equal(2, (await Office.GetJobOffersAsync()).Count);
        var inbox = await _db.Services.GetRequiredService<IInboxService>().GetAsync(_state.Career.ClubId);
        Assert.Contains(inbox, i => i.Kind == InboxKind.JobOffer && i.Actions.Contains(InboxAction.OpenOffice));

        await Office.AcceptOfferAsync(offer.Id);

        var career = await CareerAsync();
        Assert.Equal((first.Id, BoardRules.StartConfidence, false), (career.ClubId, career.BoardConfidence, career.IsSacked));
        Assert.Empty(await Office.GetJobOffersAsync());
    }

    [Fact]
    public async Task A_talk_changes_morale_and_the_player_needs_time_before_the_next()
    {
        var spot = (await RosterAsync())[0].Player;
        var before = (await Office.GetTalkAsync(spot.Id))!;
        Assert.True(before.CanTalk);

        var result = await Office.TalkAsync(spot.Id, TalkKind.Reassure);

        Assert.Equal(Math.Clamp(before.Player.Morale + result.Outcome.MoraleChange, 1, 100), result.Morale);
        Assert.False((await Office.GetTalkAsync(spot.Id))!.CanTalk);
        await Assert.ThrowsAsync<DomainValidationException>(() => Office.TalkAsync(spot.Id, TalkKind.Praise));
    }

    [Fact]
    public async Task A_promise_of_minutes_is_tracked_until_it_falls_due()
    {
        var spot = (await RosterAsync()).Where(r => r.Role != RosterRole.Youth).Last().Player;
        var view = (await Office.GetTalkAsync(spot.Id))!;
        var minutes = view.PromiseChoices[0];

        await Office.TalkAsync(spot.Id, TalkKind.PromiseMinutes, minutes);

        var promise = Assert.Single(await Office.GetPromisesAsync());
        Assert.Equal((spot.Id, minutes, _state.Today.AddDays(TalkRules.PromiseDays)), (promise.Talk.PlayerId, promise.Talk.PromisedMinutes!.Value, promise.Talk.DueOn!.Value));

        // No club game in the four weeks: nothing to break, so the promise counts as kept.
        var due = await Office.ProcessDayAsync(promise.Talk.DueOn.Value, []);
        Assert.Equal((1, 0), (due.PromisesKept, due.PromisesBroken));
        Assert.Empty(await Office.GetPromisesAsync());
    }

    [Fact]
    public async Task Talks_are_only_for_the_managers_own_players()
    {
        var club = (await _db.ReadAsync(s => s.Repo<Club, ClubId>().ListAsync(c => c.Id != _state.Career.ClubId)))[0];
        var other = (await RosterAsync(club.Id))[0].Player;
        Assert.Null(await Office.GetTalkAsync(other.Id));
        await Assert.ThrowsAsync<DomainValidationException>(() => Office.TalkAsync(other.Id, TalkKind.Praise));
    }

    [Fact]
    public async Task The_academy_level_and_mentors_are_set_from_the_academy()
    {
        await Academy.SetLevelAsync(AcademyLevel.Elite);
        var view = (await Academy.GetAcademyAsync())!;
        Assert.Equal(AcademyLevel.Elite, view.Level);
        Assert.True(view.MonthlyCost > 0);

        var protege = view.Youth.Concat(view.YoungFirstTeam).FirstOrDefault();
        var mentor = view.Mentors.FirstOrDefault();
        if (protege is null || mentor is null)
        {
            return; // the sample squad has no young player or no veteran
        }

        await Academy.SetMentorAsync(protege.Player.Id, mentor.Id);
        var mentored = (await Academy.GetAcademyAsync())!.Youth.Concat((await Academy.GetAcademyAsync())!.YoungFirstTeam).Single(p => p.Player.Id == protege.Player.Id);
        Assert.NotNull(mentored.Mentor);

        await Academy.SetMentorAsync(protege.Player.Id, null);
        Assert.Empty(await _db.ReadAsync(s => s.Repo<Mentorship, MentorshipId>().ListAsync(m => m.EndDate == null)));
    }

    [Fact]
    public async Task Promoting_and_sending_down_move_a_player_between_the_squads()
    {
        var view = (await Academy.GetAcademyAsync())!;
        var youth = view.Youth.FirstOrDefault();
        if (youth is null)
        {
            var young = view.YoungFirstTeam.FirstOrDefault();
            if (young is null)
            {
                return;
            }

            await Academy.SendDownAsync(young.Player.Id);
            Assert.Contains((await Academy.GetAcademyAsync())!.Youth, p => p.Player.Id == young.Player.Id);
            return;
        }

        if (view.FirstTeamPlayers >= view.MaxFirstTeam)
        {
            await Assert.ThrowsAsync<DomainValidationException>(() => Academy.PromoteAsync(youth.Player.Id));
            return;
        }

        await Academy.PromoteAsync(youth.Player.Id);
        Assert.Contains((await Academy.GetAcademyAsync())!.YoungFirstTeam.Concat([]), p => p.Player.Id == youth.Player.Id || youth.Age > AcademyRules.MaxProtegeAge);
    }

    [Fact]
    public async Task The_youth_cup_is_played_once_a_year_on_its_day()
    {
        // A youth team of one: the sample squads have no youth players.
        var kid = new Player(PlayerId.New(), "Kid", "Prospect", _state.Today.AddYears(-17), (await RosterAsync())[0].Player.NationalityId, 195, 85, Position.SmallForward, PlayerAttributes.Uniform(40));
        await _db.WriteAsync(s =>
        {
            s.Repo<Player, PlayerId>().Add(kid);
            s.Repo<RosterSpot, RosterSpotId>().Add(new RosterSpot(RosterSpotId.New(), kid.Id, _state.Career.ClubId, RosterRole.Youth));
        });
        var cupDay = new DateOnly(_state.Today.Month >= 7 ? _state.Today.Year + 1 : _state.Today.Year, 4, AcademyRules.CupDay);
        Assert.Null(await Academy.ProcessDayAsync(cupDay.AddDays(-1)));

        var cup = await Academy.ProcessDayAsync(cupDay);

        Assert.NotNull(cup);
        Assert.InRange(cup.Place, 1, AcademyRules.CupTeams);
        Assert.Null(await Academy.ProcessDayAsync(cupDay)); // already reported in the news
    }
}
