using Ebm.Domain.Careers;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Development;
using Ebm.Domain.Finances;
using Ebm.Domain.News;
using Ebm.Domain.Players;
using Ebm.Domain.Players.Ratings;
using Ebm.Domain.Rosters;
using Ebm.Domain.Scouting;
using Ebm.Services.Clubs;
using Ebm.Services.Data;
using Ebm.Services.Finances;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Services.Office;

/// <summary>
/// The youth academy of the career's club (docs/OFFICE.md §6): the youth squad and young first-team players,
/// promotions and demotions, mentors, the academy's budget level and the yearly youth cup.
/// </summary>
public interface IAcademyService
{
    /// <summary>The academy of the career's club, or <c>null</c> without a career.</summary>
    Task<AcademyView?> GetAcademyAsync(CancellationToken cancellationToken = default);

    /// <summary>Moves a youth player to the first team (bench), while the first team has room.</summary>
    Task PromoteAsync(PlayerId playerId, CancellationToken cancellationToken = default);

    /// <summary>Sends a first-team player aged <see cref="AcademyRules.MaxYouthAge"/> or under down to the youth squad.</summary>
    Task SendDownAsync(PlayerId playerId, CancellationToken cancellationToken = default);

    /// <summary>Gives a young player a mentor (or ends his mentorship with <c>null</c>).</summary>
    Task SetMentorAsync(PlayerId protegeId, PlayerId? mentorId, CancellationToken cancellationToken = default);

    Task SetLevelAsync(AcademyLevel level, CancellationToken cancellationToken = default);

    /// <summary>The day's turn: the academy's monthly cost on the last day of a month, the youth cup on its day.</summary>
    Task<YouthCupResult?> ProcessDayAsync(DateOnly today, CancellationToken cancellationToken = default);
}

/// <param name="Stars">Potential as 1–5 stars, as the youth coaches rate him.</param>
public sealed record AcademyPlayer(Player Player, int Age, int Overall, int Stars, string? Mentor, bool IsYouth);

public sealed record MentorOption(PlayerId Id, string Name, int Age, int Leadership, int WorkRate, string? Protege);

public sealed record AcademyView(
    Club Club,
    AcademyLevel Level,
    long MonthlyCost,
    IReadOnlyList<AcademyPlayer> Youth,
    IReadOnlyList<AcademyPlayer> YoungFirstTeam,
    IReadOnlyList<MentorOption> Mentors,
    int FirstTeamPlayers,
    int MaxFirstTeam);

internal sealed class AcademyService(IServiceScopeFactory scopes, IClubService clubs, PlayerRatingCalculator calculator) : IAcademyService
{
    public async Task<AcademyView?> GetAcademyAsync(CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await OfficeService.FindCareerAsync(s, cancellationToken).ConfigureAwait(false) is not { } career
            || await clubs.GetRosterAsync(career.ClubId, cancellationToken).ConfigureAwait(false) is not { } roster)
        {
            return null;
        }

        var today = career.CurrentDate;
        var mentorships = await ActiveAsync(s, career.ClubId, cancellationToken).ConfigureAwait(false);
        var names = roster.Players.ToDictionary(p => p.Player.Id, p => p.Player.FullName);
        AcademyPlayer Line(RosterPlayer p) => new(
            p.Player,
            p.Age,
            calculator.Evaluate(p.Player).Overall,
            Stars(p.Player.Potential),
            mentorships.FirstOrDefault(m => m.ProtegeId == p.Player.Id) is { } m ? names.GetValueOrDefault(m.MentorId) : null,
            p.Role == RosterRole.Youth);
        var youth = roster.Players.Where(p => p.Role == RosterRole.Youth).Select(Line).OrderByDescending(p => p.Stars).ThenByDescending(p => p.Overall).ToList();
        var young = roster.FirstTeam.Where(p => p.Age <= AcademyRules.MaxProtegeAge).Select(Line).OrderBy(p => p.Age).ThenByDescending(p => p.Overall).ToList();
        var mentors = roster.FirstTeam.Where(p => p.Age >= AcademyRules.MinMentorAge)
            .Select(p => new MentorOption(
                p.Player.Id,
                p.Player.FullName,
                p.Age,
                p.Player.Attributes.Leadership,
                p.Player.Attributes.WorkRate,
                mentorships.FirstOrDefault(m => m.MentorId == p.Player.Id) is { } m ? names.GetValueOrDefault(m.ProtegeId) : null))
            .OrderByDescending(m => m.Leadership + m.WorkRate).ToList();
        return new AcademyView(roster.Club, career.AcademyLevel, AcademyRules.MonthlyCost(career.AcademyLevel, roster.Club.Reputation), youth, young, mentors, roster.FirstTeam.Count(), SquadRules.Default.MaxPlayers);
    }

    public async Task PromoteAsync(PlayerId playerId, CancellationToken cancellationToken = default)
    {
        var (career, roster) = await RosterAsync(cancellationToken).ConfigureAwait(false);
        var player = roster.Players.FirstOrDefault(p => p.Player.Id == playerId && p.Role == RosterRole.Youth)
            ?? throw new DomainValidationException("He is not in your youth squad.");
        if (roster.FirstTeam.Count() >= SquadRules.Default.MaxPlayers)
        {
            throw new DomainValidationException($"The first team is full ({SquadRules.Default.MaxPlayers} players): make room first.");
        }

        await AssignAsync(career.ClubId, player.Player.Id, RosterRole.Bench, cancellationToken).ConfigureAwait(false);
    }

    public async Task SendDownAsync(PlayerId playerId, CancellationToken cancellationToken = default)
    {
        var (career, roster) = await RosterAsync(cancellationToken).ConfigureAwait(false);
        var player = roster.FirstTeam.FirstOrDefault(p => p.Player.Id == playerId)
            ?? throw new DomainValidationException("He is not in your first team.");
        if (player.Age > AcademyRules.MaxYouthAge)
        {
            throw new DomainValidationException($"Only players aged {AcademyRules.MaxYouthAge} or under can play for the youth team.");
        }

        await AssignAsync(career.ClubId, player.Player.Id, RosterRole.Youth, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetMentorAsync(PlayerId protegeId, PlayerId? mentorId, CancellationToken cancellationToken = default)
    {
        var (career, roster) = await RosterAsync(cancellationToken).ConfigureAwait(false);
        var protege = roster.Players.FirstOrDefault(p => p.Player.Id == protegeId) ?? throw new DomainValidationException("He is not at your club.");
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var repo = Repo<Mentorship, MentorshipId>(s);
        var active = (await repo.ListAsync(m => m.ClubId == career.ClubId && m.EndDate == null, cancellationToken).ConfigureAwait(false)).ToList();
        foreach (var old in active.Where(m => m.ProtegeId == protegeId || (mentorId is { } id && m.MentorId == id)))
        {
            old.End(career.CurrentDate);
        }

        if (mentorId is { } mentor)
        {
            var veteran = roster.FirstTeam.FirstOrDefault(p => p.Player.Id == mentor) ?? throw new DomainValidationException("The mentor must be in your first team.");
            if (!AcademyRules.CanMentor(veteran.Age, protege.Age))
            {
                throw new DomainValidationException($"Mentors are {AcademyRules.MinMentorAge} or older; protégés {AcademyRules.MaxProtegeAge} or younger.");
            }

            repo.Add(new Mentorship(MentorshipId.New(), career.ClubId, protegeId, mentor, career.CurrentDate));
        }

        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetLevelAsync(AcademyLevel level, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var career = await OfficeService.FindCareerAsync(s, cancellationToken).ConfigureAwait(false) ?? throw new DomainValidationException("Start a career first.");
        career.SetAcademyLevel(level);
        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<YouthCupResult?> ProcessDayAsync(DateOnly today, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        if (await OfficeService.FindCareerAsync(s, cancellationToken).ConfigureAwait(false) is not { IsSacked: false } career
            || await Repo<Club, ClubId>(s).FindAsync(career.ClubId, cancellationToken).ConfigureAwait(false) is not { } club)
        {
            return null;
        }

        if (today.AddDays(1).Day == 1)
        {
            Ledger.Book(s, club, today, FinanceCategory.YouthAcademy, -AcademyRules.MonthlyCost(career.AcademyLevel, club.Reputation), $"Youth academy ({career.AcademyLevel})");
        }

        YouthCupResult? cup = null;
        if (today.Month == AcademyRules.CupMonth && today.Day == AcademyRules.CupDay)
        {
            cup = await YouthCupAsync(s, career, club, today, cancellationToken).ConfigureAwait(false);
        }

        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return cup;
    }

    /// <summary>
    /// The youth cup: the club's academy against the seven academies of the highest-reputation clubs of its country;
    /// its two best youth players on the day earn attribute points; a news story tells the tale.
    /// </summary>
    private async Task<YouthCupResult?> YouthCupAsync(IServiceProvider s, Career career, Club club, DateOnly today, CancellationToken cancellationToken)
    {
        var key = $"youth-cup:{club.Id}:{today.Year}";
        var news = Repo<NewsItem, NewsItemId>(s);
        if ((await news.ListUntrackedAsync(n => n.Key == key, cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return null;
        }

        var spots = await Repo<RosterSpot, RosterSpotId>(s).ListUntrackedAsync(x => x.Role == RosterRole.Youth, cancellationToken).ConfigureAwait(false);
        var ids = spots.Select(x => x.PlayerId).ToList();
        var players = (await Repo<Player, PlayerId>(s).ListAsync(p => ids.Contains(p.Id) && p.RetiredOn == null, cancellationToken).ConfigureAwait(false)).ToDictionary(p => p.Id);
        var byClub = spots.Where(x => players.ContainsKey(x.PlayerId)).GroupBy(x => x.ClubId).ToDictionary(g => g.Key, g => g.Select(x => players[x.PlayerId]).ToList());
        var own = byClub.GetValueOrDefault(club.Id) ?? [];
        if (own.Count == 0)
        {
            return null;
        }

        var rivals = (await Repo<Club, ClubId>(s).ListUntrackedAsync(c => c.CountryId == club.CountryId && c.Id != club.Id, cancellationToken).ConfigureAwait(false))
            .OrderByDescending(c => c.Reputation).ThenBy(c => c.Id.Value).Take(AcademyRules.CupTeams - 1).ToList();
        var field = rivals.Select(r => AcademyRules.Strength((byClub.GetValueOrDefault(r.Id) ?? []).Select(p => calculator.Evaluate(p).Overall), AcademyLevel.Standard)).ToList();
        var random = new Random(ScoutingRules.StableSeed(club.Id.Value, career.Id.Value, today.DayNumber));
        var place = AcademyRules.Place(AcademyRules.Strength(own.Select(p => calculator.Evaluate(p).Overall), career.AcademyLevel), field, random);
        var standouts = own.Select(p => (Player: p, Score: calculator.Evaluate(p).Overall + random.Next(0, 11))).OrderByDescending(x => x.Score).ThenBy(x => x.Player.Id.Value).Take(2).ToList();
        var gain = AcademyRules.StandoutGain(place);
        foreach (var (player, _) in standouts)
        {
            var attributes = player.Attributes;
            foreach (var attribute in PlayerCatalog.Attributes.OrderBy(_ => random.Next()).Take(gain))
            {
                attributes = attributes.With(attribute, Math.Min(Player.MaxRating, attributes[attribute] + 1));
            }

            player.Develop(attributes, 0, player.Potential);
            player.ChangeMorale(4);
        }

        var result = new YouthCupResult(place, field.Count + 1, [.. standouts.Select(x => new YouthCupStandout(x.Player.Id, x.Player.FullName, x.Score))]);
        var stars = string.Join(" and ", result.Standouts.Select(x => x.Name));
        news.Add(new NewsItem(
            NewsItemId.New(),
            key,
            today,
            NewsCategory.MediaReaction,
            $"{club.Name}'s academy {result.Finish}",
            $"{club.Name}'s youth team {result.Finish} against the best academies in the country. {stars} caught the eye and should come back better players.",
            place <= 2 ? 1 : 0)
        {
            ClubId = club.Id,
            PlayerId = result.Standouts.FirstOrDefault()?.PlayerId,
        });
        return result;
    }

    /// <summary>Potential as stars: 40 or less is one star, 85 or more five.</summary>
    internal static int Stars(int potential) => Math.Clamp(1 + ((potential - 40) / 11), 1, 5);

    private async Task<(Career Career, ClubRoster Roster)> RosterAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var career = await OfficeService.FindCareerAsync(scope.ServiceProvider, cancellationToken).ConfigureAwait(false) ?? throw new DomainValidationException("Start a career first.");
        var roster = await clubs.GetRosterAsync(career.ClubId, cancellationToken).ConfigureAwait(false) ?? throw new DomainValidationException("Your club no longer exists.");
        return (career, roster);
    }

    private async Task AssignAsync(ClubId clubId, PlayerId playerId, RosterRole role, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider;
        var repo = Repo<RosterSpot, RosterSpotId>(s);
        var spot = (await repo.ListAsync(x => x.PlayerId == playerId, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (spot is null)
        {
            repo.Add(new RosterSpot(RosterSpotId.New(), playerId, clubId, role));
        }
        else
        {
            spot.Assign(role, null, null);
        }

        await s.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<Mentorship>> ActiveAsync(IServiceProvider s, ClubId clubId, CancellationToken cancellationToken) =>
        await Repo<Mentorship, MentorshipId>(s).ListUntrackedAsync(m => m.ClubId == clubId && m.EndDate == null, cancellationToken).ConfigureAwait(false);

    private static IRepository<TEntity, TId> Repo<TEntity, TId>(IServiceProvider services)
        where TEntity : Entity<TId>
        where TId : struct, IEntityId<TId> =>
        services.GetRequiredService<IRepository<TEntity, TId>>();
}
