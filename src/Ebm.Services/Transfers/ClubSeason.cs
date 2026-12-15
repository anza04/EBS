using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Competitions;
using Ebm.Domain.Countries;
using Ebm.Domain.Players;
using Ebm.Domain.Rosters;
using Ebm.Domain.Seasons;
using Ebm.Domain.Transfers;
using Ebm.Services.Clubs;
using Ebm.Services.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Services.Transfers;

/// <summary>
/// What the market needs to know about the clubs' current season: their international competition (attractiveness)
/// and their registration window (docs/TRANSFERS.md §2, §9). Reads within the caller's scope.
/// </summary>
internal static class ClubSeason
{
    /// <summary>The current season: the earliest one not yet ended (as <c>IClubService</c> registrations).</summary>
    public static async Task<Season?> CurrentAsync(IServiceProvider services, DateOnly today, CancellationToken cancellationToken) =>
        (await Repo<Season, SeasonId>(services).ListAsync(s => s.EndDate >= today, cancellationToken).ConfigureAwait(false))
            .OrderBy(s => s.StartDate)
            .FirstOrDefault();

    /// <summary>The tier of the international competition each club plays this season (clubs without one are missing).</summary>
    public static async Task<Dictionary<ClubId, int>> InternationalTiersAsync(IServiceProvider services, DateOnly today, CancellationToken cancellationToken)
    {
        if (await CurrentAsync(services, today, cancellationToken).ConfigureAwait(false) is not { } season)
        {
            return [];
        }

        var tiers = (await Repo<Competition, CompetitionId>(services).ListAsync(c => c.Type == CompetitionType.Cup && c.CountryId == null, cancellationToken).ConfigureAwait(false))
            .Select(c => (c.Id, Tier: c.ParseRules().Cup?.Entry?.Tier))
            .Where(c => c.Tier is not null)
            .ToDictionary(c => c.Id, c => c.Tier!.Value);
        if (tiers.Count == 0)
        {
            return [];
        }

        List<CompetitionId> ids = [.. tiers.Keys];
        return (await Repo<CompetitionParticipant, CompetitionParticipantId>(services)
                .ListAsync(p => p.SeasonId == season.Id && ids.Contains(p.CompetitionId), cancellationToken).ConfigureAwait(false))
            .GroupBy(p => p.ClubId)
            .ToDictionary(g => g.Key, g => g.Min(p => tiers[p.CompetitionId]));
    }

    /// <summary>The club's attractiveness to players (<see cref="ClubAttractiveness"/>).</summary>
    public static async Task<int> AttractivenessAsync(IServiceProvider services, Club club, DateOnly today, CancellationToken cancellationToken) =>
        ClubAttractiveness.Of(club.Reputation, (await InternationalTiersAsync(services, today, cancellationToken).ConfigureAwait(false)).TryGetValue(club.Id, out var tier) ? tier : null);

    /// <summary>The club's registration window today, the fewest first-team players its competitions require and its first-team size.</summary>
    public static async Task<(RegistrationWindow Window, int MinPlayers, int FirstTeam)> RegistrationAsync(IServiceProvider services, ClubId clubId, DateOnly today, CancellationToken cancellationToken)
    {
        var (window, rules, firstTeam) = await RegistrationStateAsync(services, clubId, today, cancellationToken).ConfigureAwait(false);
        return (window, rules.MinPlayers, firstTeam.Count);
    }

    /// <summary>
    /// Refuses to register a new first-team player at <paramref name="club"/> after its registration deadline, unless
    /// the club is short of players, or when he would take the first team over a foreign or non-EU limit of its
    /// competitions (docs/TRANSFERS.md §9, docs/ROSTER_RULES.md §4). A player joining the youth squad is not registered.
    /// </summary>
    public static async Task CheckRegistrationAsync(IServiceProvider services, Club club, Player player, DateOnly today, RosterRole joinAs, CancellationToken cancellationToken)
    {
        if (!joinAs.IsFirstTeam())
        {
            return;
        }

        var (window, rules, firstTeam) = await RegistrationStateAsync(services, club.Id, today, cancellationToken).ConfigureAwait(false);
        if (!window.Allows(firstTeam.Count + 1, rules.MinPlayers))
        {
            throw new DomainException($"{club.Name} cannot register a new player: {window.Message}");
        }

        if (NationalityBreach(rules, club, player, await PlayersAsync(services, [.. firstTeam.Where(id => id != player.Id)], cancellationToken).ConfigureAwait(false), await EuEeaAsync(services, cancellationToken).ConfigureAwait(false)) is { } breach)
        {
            throw new DomainException($"{club.Name} cannot register {player.FullName}: {breach}");
        }
    }

    /// <summary>Why <paramref name="player"/> cannot join <paramref name="firstTeam"/> under the nationality limits of <paramref name="rules"/>; <c>null</c> when he can.</summary>
    public static string? NationalityBreach(SquadRules rules, Club club, Player player, IReadOnlyList<Player> firstTeam, IReadOnlySet<CountryId> euEea)
    {
        if (rules.MaxForeignPlayers is { } maxForeign && player.NationalityId != club.CountryId)
        {
            var foreign = firstTeam.Count(p => p.NationalityId != club.CountryId) + 1;
            if (foreign > maxForeign)
            {
                return $"the first team would have {foreign} foreign players; at most {maxForeign} are allowed.";
            }
        }

        if (rules.MaxNonEuPlayers is { } maxNonEu && IsNonEu(player, euEea))
        {
            var nonEu = firstTeam.Count(p => IsNonEu(p, euEea)) + 1;
            if (nonEu > maxNonEu)
            {
                return $"the first team would have {nonEu} non-EU players; at most {maxNonEu} are allowed.";
            }
        }

        return null;
    }

    /// <summary>Countries in the EU/EEA.</summary>
    public static async Task<IReadOnlySet<CountryId>> EuEeaAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        (await Repo<Country, CountryId>(services).ListAsync(c => c.IsEuEea, cancellationToken).ConfigureAwait(false)).Select(c => c.Id).ToHashSet();

    public static bool IsNonEu(Player player, IReadOnlySet<CountryId> euEea) => !player.HasNationality(euEea.Contains);

    /// <summary>The window, the strictest squad rules of the club's competitions this season and its first-team players.</summary>
    private static async Task<(RegistrationWindow Window, SquadRules Rules, List<PlayerId> FirstTeam)> RegistrationStateAsync(IServiceProvider services, ClubId clubId, DateOnly today, CancellationToken cancellationToken)
    {
        var (members, _) = await ClubMembership.MembersOfAsync(services, clubId, today, cancellationToken).ConfigureAwait(false);
        var roles = (await Repo<RosterSpot, RosterSpotId>(services).ListAsync(s => s.ClubId == clubId, cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.PlayerId, s => s.Role);
        List<PlayerId> firstTeam = [.. members.Where(p => !roles.TryGetValue(p, out var role) || role.IsFirstTeam())];
        if (await CurrentAsync(services, today, cancellationToken).ConfigureAwait(false) is not { } season)
        {
            return (RegistrationWindow.Open, SquadRules.Default, firstTeam);
        }

        var entered = (await Repo<CompetitionParticipant, CompetitionParticipantId>(services)
                .ListAsync(p => p.ClubId == clubId && p.SeasonId == season.Id, cancellationToken).ConfigureAwait(false))
            .Select(p => p.CompetitionId)
            .ToList();
        var registrations = (await Repo<Competition, CompetitionId>(services).ListAsync(c => entered.Contains(c.Id), cancellationToken).ConfigureAwait(false))
            .Select(c => (c.Name, c.ParseRules().Registration))
            .ToList();
        var window = RegistrationWindow.On(today, season.StartDate, season.EndDate, registrations);
        return (window, SquadRules.Strictest(registrations.Select(r => r.Registration.Squad)), firstTeam); // Default only without competitions
    }

    private static async Task<IReadOnlyList<Player>> PlayersAsync(IServiceProvider services, List<PlayerId> ids, CancellationToken cancellationToken) =>
        await Repo<Player, PlayerId>(services).ListAsync(p => ids.Contains(p.Id), cancellationToken).ConfigureAwait(false);

    private static IRepository<TEntity, TId> Repo<TEntity, TId>(IServiceProvider services)
        where TEntity : Entity<TId>
        where TId : struct, IEntityId<TId> =>
        services.GetRequiredService<IRepository<TEntity, TId>>();
}
