using System.Globalization;
using Ebm.Domain.Careers;
using Ebm.Domain.Chemistry;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Competitions;
using Ebm.Domain.Competitions.Engine;
using Ebm.Domain.Contracts;
using Ebm.Domain.Matches;
using Ebm.Domain.Office;
using Ebm.Domain.Players;
using Ebm.Domain.Rosters;
using Ebm.Domain.Scouting;
using Ebm.Services.Chemistry;
using Ebm.Services.Clubs;
using Ebm.Services.Competitions;
using Ebm.Services.Contracts;
using Ebm.Services.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Services.Office;

/// <summary>Implements <see cref="IOfficeService"/> over the career, the competitions, the chemistry and the contracts.</summary>
internal sealed class OfficeService(
    IServiceScopeFactory scopes,
    ICompetitionService competitions,
    IChemistryService chemistry,
    IContractService contracts,
    IClubService clubs,
    GameClock clock,
    OfficeOptions options) : IOfficeService
{
    public async Task<BoardStatus?> GetBoardAsync(CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await FindCareerAsync(s, cancellationToken).ConfigureAwait(false) is not { } career
            || await Repo<Club, ClubId>(s).FindAsync(career.ClubId, cancellationToken).ConfigureAwait(false) is not { } club)
        {
            return null;
        }

        var verdict = await ObjectivesAsync(s, career, club, final: false, cancellationToken).ConfigureAwait(false);
        var games = (await ClubGamesAsync(s, career.ClubId, career.JoinedClubOn, clock.Today, cancellationToken).ConfigureAwait(false)).Count;
        return new BoardStatus(career, club, BoardRules.Mood(career.BoardConfidence), games, verdict.Objectives);
    }

    public async Task<IReadOnlyList<JobOfferLine>> GetJobOffersAsync(CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var today = clock.Today;
        var offers = (await Repo<JobOffer, JobOfferId>(s).ListUntrackedAsync(o => o.Status == JobOfferStatus.Open, cancellationToken).ConfigureAwait(false))
            .Where(o => o.IsOpenOn(today)).OrderByDescending(o => o.OfferedOn).ToList();
        if (offers.Count == 0 || await FindCareerAsync(s, cancellationToken).ConfigureAwait(false) is not { } career)
        {
            return [];
        }

        var clubRepo = Repo<Club, ClubId>(s);
        List<JobOfferLine> lines = [];
        foreach (var offer in offers)
        {
            if (await clubRepo.FindAsync(offer.ClubId, cancellationToken).ConfigureAwait(false) is { } club)
            {
                lines.Add(new JobOfferLine(offer, club, (await LeagueAsync(s, club.Id, career.SeasonId, cancellationToken).ConfigureAwait(false))?.Name ?? "—"));
            }
        }

        return lines;
    }

    public async Task AcceptOfferAsync(JobOfferId offerId, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var career = await RequireCareerAsync(s, cancellationToken).ConfigureAwait(false);
        var offerRepo = Repo<JobOffer, JobOfferId>(s);
        var offer = await offerRepo.FindAsync(offerId, cancellationToken).ConfigureAwait(false);
        if (offer is null || !offer.IsOpenOn(career.CurrentDate))
        {
            throw new DomainValidationException("This job offer is no longer open.");
        }

        if (await LeagueAsync(s, offer.ClubId, career.SeasonId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new DomainValidationException("That club does not play in a league this season.");
        }

        offer.Close(JobOfferStatus.Accepted);
        foreach (var other in await offerRepo.ListAsync(o => o.Status == JobOfferStatus.Open && o.Id != offerId, cancellationToken).ConfigureAwait(false))
        {
            other.Close(JobOfferStatus.Declined);
        }

        career.JoinClub(offer.ClubId);
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeclineOfferAsync(JobOfferId offerId, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var career = await RequireCareerAsync(s, cancellationToken).ConfigureAwait(false);
        var offer = await Repo<JobOffer, JobOfferId>(s).FindAsync(offerId, cancellationToken).ConfigureAwait(false);
        if (offer is null || !offer.IsOpenOn(career.CurrentDate))
        {
            throw new DomainValidationException("This job offer is no longer open.");
        }

        if (career.IsSacked && (await Repo<JobOffer, JobOfferId>(s).ListAsync(o => o.Status == JobOfferStatus.Open, cancellationToken).ConfigureAwait(false)).Count(o => o.IsOpenOn(career.CurrentDate)) <= 1)
        {
            throw new DomainValidationException("This is your last offer: without a club you cannot go on.");
        }

        offer.Close(JobOfferStatus.Declined);
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- press conferences

    public async Task<PressConference?> GetPressConferenceAsync(CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        return (await ConferenceAsync(s, cancellationToken).ConfigureAwait(false))?.Conference;
    }

    public async Task<PressResult> AnswerAsync(PressTopic topic, PressTone tone, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var (conference, career, opponent) = await ConferenceAsync(s, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainValidationException("There is no press conference today.");
        var question = conference.Questions.FirstOrDefault(q => q.Topic == topic)
            ?? throw new DomainValidationException("That question has been answered already.");
        var option = question.Option(tone);
        var effect = option.Effect;
        await MoraleAsync(s, career.ClubId, effect.Team, question.Player, effect.Player, cancellationToken).ConfigureAwait(false);
        if (conference.Moment == PressMoment.PreMatch && effect.Opponent != 0)
        {
            await MoraleAsync(s, opponent, effect.Opponent, null, 0, cancellationToken).ConfigureAwait(false);
        }

        career.ChangeConfidence(effect.Board);
        career.ChangeReputation(effect.Reputation);
        Repo<PressAnswer, PressConferenceId>(s).Add(new PressAnswer(PressConferenceId.New(), conference.FixtureId, conference.Moment, career.CurrentDate, topic, tone));
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new PressResult(option.Reaction, effect);
    }

    /// <summary>Today's conference with the tracked career and the opponent, or <c>null</c>.</summary>
    private async Task<(PressConference Conference, Career Career, ClubId Opponent)?> ConferenceAsync(IServiceProvider s, CancellationToken cancellationToken)
    {
        if (await FindCareerAsync(s, cancellationToken).ConfigureAwait(false) is not { IsSacked: false, AssistantManages: false } career)
        {
            return null;
        }

        var today = career.CurrentDate;
        var club = career.ClubId;
        var fixture = (await Repo<Fixture, FixtureId>(s).ListUntrackedAsync(f => f.Date == today && (f.HomeClubId == club || f.AwayClubId == club), cancellationToken).ConfigureAwait(false))
            .OrderBy(f => f.Id.Value).FirstOrDefault();
        if (fixture is null)
        {
            return null;
        }

        var match = (await Repo<Match, MatchId>(s).ListUntrackedAsync(m => m.FixtureId == fixture.Id, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (match is { IsForfeit: true })
        {
            return null;
        }

        var moment = match is null ? PressMoment.PreMatch : PressMoment.PostMatch;
        var answered = (await Repo<PressAnswer, PressConferenceId>(s).ListUntrackedAsync(a => a.FixtureId == fixture.Id, cancellationToken).ConfigureAwait(false))
            .Where(a => a.Moment == moment).Select(a => a.Topic).ToHashSet();
        var opponentId = fixture.HomeClubId == club ? fixture.AwayClubId : fixture.HomeClubId;
        var clubRepo = Repo<Club, ClubId>(s);
        var own = await clubRepo.FindAsync(club, cancellationToken).ConfigureAwait(false);
        var opponent = await clubRepo.FindAsync(opponentId, cancellationToken).ConfigureAwait(false);
        if (own is null || opponent is null)
        {
            return null;
        }

        var results = await ResultsAsync(s, club, career.SeasonId, today, cancellationToken).ConfigureAwait(false);
        var streak = Streak(results.Where(r => r.Fixture.Id != fixture.Id));
        var derby = own.City is { Length: > 0 } city && string.Equals(city, opponent.City, StringComparison.OrdinalIgnoreCase);
        var big = fixture.Stage != FixtureStage.RegularSeason || opponent.Reputation >= own.Reputation + BoardRules.UpsetGap;
        bool? won = null;
        var margin = 0;
        PressPlayer? star = null;
        var freeThrowGap = 0;
        if (match is not null)
        {
            var home = fixture.HomeClubId == club;
            margin = home ? match.HomeScore - match.AwayScore : match.AwayScore - match.HomeScore;
            won = margin > 0;
            var lines = await Repo<PlayerMatchStatistics, PlayerMatchStatisticsId>(s).ListUntrackedAsync(l => l.MatchId == match.Id, cancellationToken).ConfigureAwait(false);
            freeThrowGap = lines.Where(l => l.ClubId != club).Sum(l => l.BoxScore.FreeThrowAttempted) - lines.Where(l => l.ClubId == club).Sum(l => l.BoxScore.FreeThrowAttempted);
            if (lines.Where(l => l.ClubId == club).MaxBy(l => l.BoxScore.Points) is { } best
                && await Repo<Player, PlayerId>(s).FindAsync(best.PlayerId, cancellationToken).ConfigureAwait(false) is { } player)
            {
                star = new PressPlayer(player.Id, player.LastName);
            }
        }

        var unhappy = (await chemistry.GetClubChemistryAsync(club, cancellationToken).ConfigureAwait(false))?.Members
            .Where(m => m.Satisfaction == RoleSatisfaction.Unhappy || m.Place.Player.Morale <= ChemistryModel.UnhappyMorale)
            .OrderBy(m => m.Place.Rank).Select(m => new PressPlayer(m.Place.Player.Id, m.Place.Player.LastName)).FirstOrDefault();
        var context = new PressContext(moment, own.Name, opponent.Name, derby, big, won, margin, streak, career.BoardConfidence)
        {
            Unhappy = unhappy,
            Star = star,
            FreeThrowGap = freeThrowGap,
        };
        var questions = PressRules.Questions(context).Where(q => !answered.Contains(q.Topic)).ToList();
        if (questions.Count == 0)
        {
            return null;
        }

        var title = moment == PressMoment.PreMatch ? $"Pre-game press conference: {own.Name} – {opponent.Name}" : $"Post-game press conference: {own.Name} – {opponent.Name}";
        return (new PressConference(fixture.Id, moment, title, questions), career, opponentId);
    }

    /// <summary>Morale for a club's first team (scaled by work rate when negative) and, separately, for one player.</summary>
    private async Task MoraleAsync(IServiceProvider s, ClubId clubId, int team, PlayerId? playerId, int player, CancellationToken cancellationToken)
    {
        if (team == 0 && (playerId is null || player == 0))
        {
            return;
        }

        var roster = await clubs.GetRosterAsync(clubId, cancellationToken).ConfigureAwait(false);
        List<PlayerId> ids = [.. (roster?.FirstTeam ?? []).Select(p => p.Player.Id)];
        if (playerId is { } target && !ids.Contains(target))
        {
            ids.Add(target);
        }

        foreach (var p in await Repo<Player, PlayerId>(s).ListAsync(p => ids.Contains(p.Id), cancellationToken).ConfigureAwait(false))
        {
            p.ChangeMorale(p.Id == playerId ? player : PressRules.PlayerShare(team, p.Attributes.WorkRate));
        }
    }

    // ---------------------------------------------------------------- talks

    public async Task<TalkView?> GetTalkAsync(PlayerId playerId, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        return (await TalkContextAsync(s, playerId, cancellationToken).ConfigureAwait(false))?.View;
    }

    public async Task<TalkResult> TalkAsync(PlayerId playerId, TalkKind kind, int? promisedMinutes = null, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var (view, context, career) = await TalkContextAsync(s, playerId, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainValidationException("You can only talk to players of your club.");
        if (!view.CanTalk)
        {
            throw new DomainValidationException($"You talked to {view.Player.FullName} recently. Try again from {view.NextTalk:d MMM}.");
        }

        if (kind == TalkKind.PromiseMinutes && view.OpenPromise is not null)
        {
            throw new DomainValidationException($"You already promised {view.Player.FullName} minutes. Keep that promise first.");
        }

        var outcome = TalkRules.Talk(kind, context, promisedMinutes);
        var player = (await Repo<Player, PlayerId>(s).FindAsync(playerId, cancellationToken).ConfigureAwait(false))!;
        player.ChangeMorale(outcome.MoraleChange);
        Repo<PlayerTalk, PlayerTalkId>(s).Add(new PlayerTalk(PlayerTalkId.New(), playerId, career.ClubId, career.CurrentDate, kind, outcome.MoraleChange, kind == TalkKind.PromiseMinutes ? promisedMinutes : null));
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new TalkResult(outcome, player.Morale);
    }

    public async Task<IReadOnlyList<PromiseLine>> GetPromisesAsync(CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await FindCareerAsync(s, cancellationToken).ConfigureAwait(false) is not { } career)
        {
            return [];
        }

        var open = (await Repo<PlayerTalk, PlayerTalkId>(s).ListUntrackedAsync(t => t.ClubId == career.ClubId && t.DueOn != null, cancellationToken).ConfigureAwait(false))
            .Where(t => t.IsOpenPromise).OrderBy(t => t.DueOn).ToList();
        List<PromiseLine> lines = [];
        foreach (var talk in open)
        {
            var player = await Repo<Player, PlayerId>(s).FindAsync(talk.PlayerId, cancellationToken).ConfigureAwait(false);
            lines.Add(new PromiseLine(talk, player?.FullName ?? "?", await MinutesPerGameAsync(s, talk, career.CurrentDate, cancellationToken).ConfigureAwait(false)));
        }

        return lines;
    }

    private async Task<(TalkView View, TalkContext Context, Career Career)?> TalkContextAsync(IServiceProvider s, PlayerId playerId, CancellationToken cancellationToken)
    {
        if (await FindCareerAsync(s, cancellationToken).ConfigureAwait(false) is not { IsSacked: false } career)
        {
            return null;
        }

        var room = await chemistry.GetClubChemistryAsync(career.ClubId, cancellationToken).ConfigureAwait(false);
        var member = room?.Members.FirstOrDefault(m => m.Place.Player.Id == playerId);
        Player player;
        if (member is not null)
        {
            player = member.Place.Player;
        }
        else
        {
            // Youth players are not in the dressing room's hierarchy but can be talked to.
            var roster = await clubs.GetRosterAsync(career.ClubId, cancellationToken).ConfigureAwait(false);
            if (roster?.Players.FirstOrDefault(p => p.Player.Id == playerId) is not { } rostered)
            {
                return null;
            }

            player = rostered.Player;
        }

        var talks = (await Repo<PlayerTalk, PlayerTalkId>(s).ListUntrackedAsync(t => t.ClubId == career.ClubId, cancellationToken).ConfigureAwait(false)).ToList();
        var mine = talks.Where(t => t.PlayerId == playerId).OrderByDescending(t => t.Date).ToList();
        var today = career.CurrentDate;
        DateOnly? next = mine.FirstOrDefault() is { } last && !TalkRules.CanTalk(last.Date, today) ? last.Date.AddDays(TalkRules.CooldownDays) : null;
        var context = new TalkContext(
            player.LastName,
            player.Morale,
            PlayerForm.Trend(player, today),
            player.Attributes.WorkRate,
            member?.Place.ExpectedMinutes ?? PromiseRules.Minutes(SquadRole.Prospect),
            member?.RecentMinutes,
            talks.Count(t => t.Promise == PromiseStatus.Broken));
        var view = new TalkView(player, member?.RecentMinutes, context.ExpectedMinutes, next, TalkRules.PromiseChoices(context), mine.FirstOrDefault(t => t.IsOpenPromise));
        return (view, context, career);
    }

    /// <summary>Minutes per club game of the promised player since the talk; <c>null</c> when the club has not played.</summary>
    private static async Task<double?> MinutesPerGameAsync(IServiceProvider s, PlayerTalk talk, DateOnly until, CancellationToken cancellationToken)
    {
        var games = await ClubGamesAsync(s, talk.ClubId, talk.Date.AddDays(1), until, cancellationToken).ConfigureAwait(false);
        if (games.Count == 0)
        {
            return null;
        }

        List<MatchId> ids = [.. games.Select(g => g.Match.Id)];
        var minutes = (await Repo<PlayerMatchStatistics, PlayerMatchStatisticsId>(s).ListUntrackedAsync(l => l.PlayerId == talk.PlayerId && ids.Contains(l.MatchId), cancellationToken).ConfigureAwait(false))
            .Sum(l => l.BoxScore.Minutes);
        return minutes / (double)games.Count;
    }

    // ---------------------------------------------------------------- the day and the season

    public async Task<OfficeDay> ProcessDayAsync(DateOnly today, IReadOnlyCollection<MatchId> playedToday, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playedToday);
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await FindCareerAsync(s, cancellationToken).ConfigureAwait(false) is not { } career)
        {
            return OfficeDay.None;
        }

        var offerRepo = Repo<JobOffer, JobOfferId>(s);
        foreach (var offer in (await offerRepo.ListAsync(o => o.Status == JobOfferStatus.Open, cancellationToken).ConfigureAwait(false)).Where(o => o.ExpiresOn < today))
        {
            offer.Close(JobOfferStatus.Expired);
        }

        if (career.IsSacked || career.AssistantManages)
        {
            await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return OfficeDay.None;
        }

        var clubRepo = Repo<Club, ClubId>(s);
        var club = (await clubRepo.FindAsync(career.ClubId, cancellationToken).ConfigureAwait(false))!;
        var change = 0;

        // The club's games of the day.
        foreach (var (fixture, match) in (await ClubGamesAsync(s, club.Id, today, today, cancellationToken).ConfigureAwait(false)).Where(g => playedToday.Contains(g.Match.Id)))
        {
            var home = fixture.HomeClubId == club.Id;
            var margin = home ? match.HomeScore - match.AwayScore : match.AwayScore - match.HomeScore;
            var opponent = await clubRepo.FindAsync(home ? fixture.AwayClubId : fixture.HomeClubId, cancellationToken).ConfigureAwait(false);
            change += BoardRules.GameChange(margin > 0, margin, club.Reputation, opponent?.Reputation ?? club.Reputation, fixture.Stage != FixtureStage.RegularSeason);
        }

        // Monday: the table (only in weeks the club played: not over the summer or the winter break); the first
        // Monday of the month, the money too.
        if (today.DayOfWeek == DayOfWeek.Monday)
        {
            var playedThisWeek = (await ClubGamesAsync(s, club.Id, today.AddDays(-7), today, cancellationToken).ConfigureAwait(false)).Count > 0;
            var league = playedThisWeek ? await LeagueStatusAsync(s, career, club, cancellationToken).ConfigureAwait(false) : null;
            var monthly = today.Day <= 7;
            var book = monthly ? await contracts.GetClubContractsAsync(club.Id, cancellationToken).ConfigureAwait(false) : null;
            change += BoardRules.WeekChange(league?.Position, league?.Target ?? 1, league?.Played ?? 0, book is { WageBudgetLeft: < 0 }, monthly && club.Balance < 0);
        }

        // Due promises of minutes.
        int kept = 0, broken = 0;
        foreach (var talk in (await Repo<PlayerTalk, PlayerTalkId>(s).ListAsync(t => t.ClubId == club.Id && t.DueOn != null && t.DueOn <= today, cancellationToken).ConfigureAwait(false)).Where(t => t.IsOpenPromise))
        {
            var perGame = await MinutesPerGameAsync(s, talk, today, cancellationToken).ConfigureAwait(false);
            var ok = perGame is not { } m || TalkRules.Kept(talk.PromisedMinutes!.Value, m);
            talk.Review(ok);
            if (await Repo<Player, PlayerId>(s).FindAsync(talk.PlayerId, cancellationToken).ConfigureAwait(false) is { } player)
            {
                player.ChangeMorale(ok ? TalkRules.KeptMorale : TalkRules.BrokenMorale);
            }

            kept += ok ? 1 : 0;
            broken += ok ? 0 : 1;
        }

        if (broken > 0)
        {
            await MoraleAsync(s, club.Id, TalkRules.BrokenTeamMorale * broken, null, 0, cancellationToken).ConfigureAwait(false);
        }

        career.ChangeConfidence(change);
        var offers = 0;
        var sacked = false;
        var random = new Random(ScoutingRules.StableSeed(career.Id.Value, club.Id.Value, today.DayNumber));
        var games = (await ClubGamesAsync(s, club.Id, career.JoinedClubOn, today, cancellationToken).ConfigureAwait(false)).Count;
        if (options.BoardCanSack && BoardRules.ShouldSack(career.BoardConfidence, games))
        {
            sacked = true;
            career.Sack();
            career.ChangeReputation(-6);
            offers = await OffersAsync(s, career, club, sacked: true, max: 3, random, $"needs a new head coach after you left {club.Name}", cancellationToken).ConfigureAwait(false);
        }
        else if (today.Day == 1 && career.BoardConfidence >= 70 && random.NextDouble() < BoardRules.MonthlyApproachChance)
        {
            offers = await OffersAsync(s, career, club, sacked: false, max: 1, random, $"has been impressed by your work at {club.Name}", cancellationToken).ConfigureAwait(false);
        }

        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new OfficeDay(change, sacked, offers, kept, broken);
    }

    public async Task<OfficeDay> ProcessSeasonEndAsync(bool leagueObjectiveMet, bool champion, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await FindCareerAsync(s, cancellationToken).ConfigureAwait(false) is not { IsSacked: false, AssistantManages: false } career
            || await Repo<Club, ClubId>(s).FindAsync(career.ClubId, cancellationToken).ConfigureAwait(false) is not { } club)
        {
            return OfficeDay.None;
        }

        var verdict = await ObjectivesAsync(s, career, club, final: true, cancellationToken).ConfigureAwait(false);
        var change = BoardRules.SeasonChange(leagueObjectiveMet, champion, verdict.FinancesMet, verdict.YouthMet);
        career.ChangeConfidence(change);
        career.ChangeReputation(BoardRules.ReputationChange(leagueObjectiveMet, champion, club.Reputation, career.ManagerReputation));
        var random = new Random(ScoutingRules.StableSeed(career.Id.Value, club.Id.Value, career.CurrentDate.DayNumber + 1));
        int offers;
        var sacked = options.BoardCanSack && career.BoardConfidence <= BoardRules.SackThreshold + 10;
        if (sacked)
        {
            career.Sack();
            career.ChangeReputation(-6);
            offers = await OffersAsync(s, career, club, sacked: true, max: 3, random, $"needs a new head coach after you left {club.Name}", cancellationToken).ConfigureAwait(false);
        }
        else
        {
            career.SetConfidence(BoardRules.NewSeasonConfidence(career.BoardConfidence));
            offers = leagueObjectiveMet
                ? await OffersAsync(s, career, club, sacked: false, max: 2, random, $"wants you after your season at {club.Name}", cancellationToken).ConfigureAwait(false)
                : 0;
        }

        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new OfficeDay(change, sacked, offers, 0, 0);
    }

    /// <summary>Makes job offers from clubs entered in a league of the career season. Returns how many.</summary>
    private static async Task<int> OffersAsync(IServiceProvider s, Career career, Club current, bool sacked, int max, Random random, string why, CancellationToken cancellationToken)
    {
        var leagues = (await Repo<Competition, CompetitionId>(s).ListUntrackedAsync(c => c.Type == CompetitionType.League, cancellationToken).ConfigureAwait(false)).Select(c => c.Id).ToHashSet();
        var entered = (await Repo<CompetitionParticipant, CompetitionParticipantId>(s).ListUntrackedAsync(p => p.SeasonId == career.SeasonId, cancellationToken).ConfigureAwait(false))
            .Where(p => leagues.Contains(p.CompetitionId)).Select(p => p.ClubId).ToHashSet();
        var open = (await Repo<JobOffer, JobOfferId>(s).ListUntrackedAsync(o => o.Status == JobOfferStatus.Open, cancellationToken).ConfigureAwait(false)).Select(o => o.ClubId).ToHashSet();
        var candidates = (await Repo<Club, ClubId>(s).ListUntrackedAsync(null, cancellationToken).ConfigureAwait(false))
            .Where(c => c.Id != current.Id && entered.Contains(c.Id) && !open.Contains(c.Id))
            .Select(c => new JobCandidate(c.Id, c.Reputation)).ToList();
        var names = (await Repo<Club, ClubId>(s).ListUntrackedAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id, c => c.Name);
        var picked = BoardRules.Offers(candidates, career.ManagerReputation, current.Reputation, sacked, max, random);
        foreach (var id in picked)
        {
            Repo<JobOffer, JobOfferId>(s).Add(new JobOffer(JobOfferId.New(), id, career.CurrentDate, career.CurrentDate.AddDays(BoardRules.OfferDays), $"{names[id]} {why}."));
        }

        return picked.Count;
    }

    // ---------------------------------------------------------------- objectives

    private sealed record LeagueStatus(Competition Competition, int? Position, int Target, int Played, int Clubs);

    private sealed record Verdict(IReadOnlyList<BoardObjective> Objectives, bool FinancesMet, bool YouthMet);

    private async Task<LeagueStatus?> LeagueStatusAsync(IServiceProvider s, Career career, Club club, CancellationToken cancellationToken)
    {
        if (await LeagueAsync(s, club.Id, career.SeasonId, cancellationToken).ConfigureAwait(false) is not { } league)
        {
            return null;
        }

        var table = await competitions.GetStandingsAsync(league.Id, career.SeasonId, cancellationToken).ConfigureAwait(false);
        var rules = league.ParseRules();
        var playoffCut = rules.Playoffs is { } p ? p.LastQualifyingPosition : 0;
        var target = BoardRules.TargetPosition(club.BoardExpectation, table.Count, playoffCut, rules.Promotion.Places, rules.Relegation.Direct);
        var row = table.FirstOrDefault(r => r.ClubId == club.Id);
        return new LeagueStatus(league, row?.Position, target, row?.Played ?? 0, table.Count);
    }

    private async Task<Verdict> ObjectivesAsync(IServiceProvider s, Career career, Club club, bool final, CancellationToken cancellationToken)
    {
        var c = CultureInfo.CurrentCulture;
        List<BoardObjective> list = [];
        var league = await LeagueStatusAsync(s, career, club, cancellationToken).ConfigureAwait(false);
        var aim = club.BoardExpectation switch
        {
            BoardExpectation.WinTitle => "Win the league",
            BoardExpectation.WinPromotion => "Win promotion",
            BoardExpectation.ReachPlayoffs => "Reach the playoffs",
            BoardExpectation.MidTable => "Finish mid-table",
            _ => "Avoid relegation",
        };
        if (league is not null)
        {
            var onTrack = league.Position is not { } pos || league.Played < BoardRules.TableGames || pos <= league.Target;
            var where = league.Position is { } at ? string.Create(c, $"{Ordinal(at)} of {league.Clubs} after {league.Played} games; the board expects {Ordinal(league.Target)} or better.") : "The season has not started.";
            list.Add(new BoardObjective(BoardObjectiveKind.League, $"{aim} ({league.Competition.Name})", where, onTrack ? ObjectiveProgress.OnTrack : ObjectiveProgress.Behind));
        }

        var book = await contracts.GetClubContractsAsync(club.Id, cancellationToken).ConfigureAwait(false);
        var financesMet = book is not { WageBudgetLeft: < 0 } && club.Balance >= 0;
        list.Add(new BoardObjective(
            BoardObjectiveKind.Finances,
            "Stay within the wage budget and out of debt",
            book is null ? string.Empty : string.Create(c, $"Wage budget left: {book.WageBudgetLeft:N0} €; balance {club.Balance:N0} €."),
            final ? financesMet ? ObjectiveProgress.Met : ObjectiveProgress.Missed : financesMet ? ObjectiveProgress.OnTrack : ObjectiveProgress.Behind));

        var minutes = await YouthMinutesAsync(s, career, club.Id, cancellationToken).ConfigureAwait(false);
        var youthMet = minutes >= BoardRules.YouthMinutesTarget;
        list.Add(new BoardObjective(
            BoardObjectiveKind.Youth,
            $"Give players aged {BoardRules.YoungAge} or under {BoardRules.YouthMinutesTarget} first-team minutes",
            string.Create(c, $"{minutes} minutes so far this season."),
            youthMet ? ObjectiveProgress.Met : final ? ObjectiveProgress.Missed : ObjectiveProgress.Behind));
        return new Verdict(list, financesMet, youthMet);
    }

    private static async Task<int> YouthMinutesAsync(IServiceProvider s, Career career, ClubId clubId, CancellationToken cancellationToken)
    {
        var fixtures = (await Repo<Fixture, FixtureId>(s).ListUntrackedAsync(f => f.SeasonId == career.SeasonId && (f.HomeClubId == clubId || f.AwayClubId == clubId), cancellationToken).ConfigureAwait(false))
            .Select(f => f.Id).ToList();
        if (fixtures.Count == 0)
        {
            return 0;
        }

        var matches = (await Repo<Match, MatchId>(s).ListUntrackedAsync(m => fixtures.Contains(m.FixtureId), cancellationToken).ConfigureAwait(false)).Select(m => m.Id).ToList();
        var lines = await Repo<PlayerMatchStatistics, PlayerMatchStatisticsId>(s).ListUntrackedAsync(l => l.ClubId == clubId && matches.Contains(l.MatchId), cancellationToken).ConfigureAwait(false);
        var ids = lines.Select(l => l.PlayerId).Distinct().ToList();
        var young = (await Repo<Player, PlayerId>(s).ListUntrackedAsync(p => ids.Contains(p.Id), cancellationToken).ConfigureAwait(false))
            .Where(p => p.AgeOn(career.CurrentDate) <= BoardRules.YoungAge).Select(p => p.Id).ToHashSet();
        return lines.Where(l => young.Contains(l.PlayerId)).Sum(l => l.BoxScore.Minutes);
    }

    // ---------------------------------------------------------------- queries

    /// <summary>The club's played (not forfeited) games between two dates, inclusive, oldest first.</summary>
    internal static async Task<IReadOnlyList<(Fixture Fixture, Match Match)>> ClubGamesAsync(IServiceProvider s, ClubId clubId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var fixtures = (await Repo<Fixture, FixtureId>(s).ListUntrackedAsync(f => f.Date >= from && f.Date <= to && (f.HomeClubId == clubId || f.AwayClubId == clubId), cancellationToken).ConfigureAwait(false))
            .ToDictionary(f => f.Id);
        if (fixtures.Count == 0)
        {
            return [];
        }

        var ids = fixtures.Keys.ToList();
        return [.. (await Repo<Match, MatchId>(s).ListUntrackedAsync(m => ids.Contains(m.FixtureId) && !m.IsForfeit, cancellationToken).ConfigureAwait(false))
            .Select(m => (fixtures[m.FixtureId], m)).OrderBy(x => x.Item1.Date).ThenBy(x => x.Item1.Id.Value)];
    }

    /// <summary>The club's results of the season up to a day, oldest first, as (fixture, won).</summary>
    private static async Task<IReadOnlyList<(Fixture Fixture, bool Won)>> ResultsAsync(IServiceProvider s, ClubId clubId, Domain.Seasons.SeasonId seasonId, DateOnly until, CancellationToken cancellationToken) =>
        [.. (await ClubGamesAsync(s, clubId, DateOnly.MinValue, until, cancellationToken).ConfigureAwait(false))
            .Where(g => g.Fixture.SeasonId == seasonId)
            .Select(g => (g.Fixture, g.Fixture.HomeClubId == clubId ? g.Match.HomeScore > g.Match.AwayScore : g.Match.AwayScore > g.Match.HomeScore))];

    /// <summary>Wins (positive) or defeats (negative) in a row at the end of the results.</summary>
    internal static int Streak(IEnumerable<(Fixture Fixture, bool Won)> results)
    {
        var streak = 0;
        foreach (var (_, won) in results.Reverse())
        {
            if (streak == 0)
            {
                streak = won ? 1 : -1;
            }
            else if (won == streak > 0)
            {
                streak += won ? 1 : -1;
            }
            else
            {
                break;
            }
        }

        return streak;
    }

    /// <summary>The league competition the club is entered in this season, if any.</summary>
    internal static async Task<Competition?> LeagueAsync(IServiceProvider s, ClubId clubId, Domain.Seasons.SeasonId seasonId, CancellationToken cancellationToken)
    {
        var entries = (await Repo<CompetitionParticipant, CompetitionParticipantId>(s).ListUntrackedAsync(p => p.ClubId == clubId && p.SeasonId == seasonId, cancellationToken).ConfigureAwait(false))
            .Select(p => p.CompetitionId).ToList();
        return entries.Count == 0
            ? null
            : (await Repo<Competition, CompetitionId>(s).ListUntrackedAsync(c => entries.Contains(c.Id) && c.Type == CompetitionType.League, cancellationToken).ConfigureAwait(false))
                .OrderBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault();
    }

    internal static async Task<Career?> FindCareerAsync(IServiceProvider s, CancellationToken cancellationToken) =>
        (await Repo<Career, CareerId>(s).ListAsync(null, cancellationToken).ConfigureAwait(false)).FirstOrDefault();

    private static async Task<Career> RequireCareerAsync(IServiceProvider s, CancellationToken cancellationToken) =>
        await FindCareerAsync(s, cancellationToken).ConfigureAwait(false) ?? throw new DomainValidationException("Start a career first.");

    private static string Ordinal(int n) => n + (n % 100 is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

    private static IRepository<TEntity, TId> Repo<TEntity, TId>(IServiceProvider services)
        where TEntity : Entity<TId>
        where TId : struct, IEntityId<TId> =>
        services.GetRequiredService<IRepository<TEntity, TId>>();
}
