using Ebm.Domain.Clubs;
using Ebm.Domain.Competitions;
using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;
using Ebm.Domain.Seasons;

namespace Ebm.Services.Matches;

/// <summary>
/// Plays fixtures with the match engine and stores their results and box scores (docs/MATCH_ENGINE.md §6). One DI
/// scope per call; rule violations throw <see cref="Domain.Common.DomainException"/>.
/// </summary>
public interface IMatchService
{
    /// <summary>Every competition season with entered clubs, newest season first.</summary>
    Task<IReadOnlyList<CompetitionSeason>> GetCompetitionSeasonsAsync(CancellationToken cancellationToken = default);

    /// <summary>The fixtures of a competition season in date order, with their results.</summary>
    Task<IReadOnlyList<FixtureLine>> GetFixturesAsync(CompetitionId competitionId, SeasonId seasonId, CancellationToken cancellationToken = default);

    /// <summary>Both teams' matchday squads and tactics as they are now, or <c>null</c> when the fixture does not exist.</summary>
    Task<MatchPreview?> GetPreviewAsync(FixtureId fixtureId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a match: squads come from the clubs' rosters, tactics from their selected tactics. Nothing is stored until
    /// <see cref="SaveAsync"/>. <paramref name="seed"/> makes the match reproducible (random when omitted).
    /// </summary>
    Task<MatchSession> StartAsync(FixtureId fixtureId, SimulationMode mode, int? seed = null, CancellationToken cancellationToken = default);

    /// <summary>Stores a finished match: result, standings and every player's box score, in one transaction.</summary>
    Task<MatchId> SaveAsync(MatchSession session, CancellationToken cancellationToken = default);

    /// <summary>Instant mode: simulates the fixture to the end and stores it.</summary>
    Task<MatchReport> PlayAsync(FixtureId fixtureId, int? seed = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Plays the fixture instantly and stores it, like <see cref="PlayAsync"/>, except that a club that cannot field
    /// five players forfeits (20–0, no box score) instead of failing. Used by the career calendar.
    /// </summary>
    Task<Match> PlayOrForfeitAsync(FixtureId fixtureId, int? seed = null, CancellationToken cancellationToken = default);

    /// <summary>A stored match with its box score, or <c>null</c> when it does not exist.</summary>
    Task<MatchReport?> GetReportAsync(MatchId matchId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every box-score line the club's players recorded for it in a season, across all competitions. Without
    /// <paramref name="seasonId"/>, the newest season in which the club has played a match (else its newest season).
    /// <c>null</c> when the club does not exist.
    /// </summary>
    Task<ClubSeasonStatistics?> GetClubSeasonStatisticsAsync(ClubId clubId, SeasonId? seasonId = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// A club's player statistics in one season (<paramref name="Season"/> is <c>null</c> when the club has no fixtures):
/// the seasons it has fixtures in (newest first), the competitions it played in that season and one line per player per match.
/// </summary>
public sealed record ClubSeasonStatistics(
    Club Club,
    IReadOnlyList<Season> Seasons,
    Season? Season,
    IReadOnlyList<Competition> Competitions,
    IReadOnlyList<SeasonStatLine> Lines);

/// <summary>One player's box score in one match of the season. The player may have left the club since.</summary>
public sealed record SeasonStatLine(PlayerId PlayerId, string Player, CompetitionId CompetitionId, BoxScore BoxScore);

/// <summary>A competition in one season.</summary>
public sealed record CompetitionSeason(Competition Competition, Season Season)
{
    public string Name => $"{Competition.Name} {Season.Name}";
}

/// <summary>One fixture of a schedule. <paramref name="Match"/> is set once played.</summary>
public sealed record FixtureLine(Fixture Fixture, string HomeClub, string AwayClub, Match? Match);

/// <summary>What the match preview shows.</summary>
public sealed record MatchPreview(Fixture Fixture, string Competition, TeamSheet Home, TeamSheet Away, Match? Result)
{
    /// <summary>Key matchup and the bookmakers' view (docs/MATCH_ENGINE.md §12.6).</summary>
    public MatchOutlook? Outlook { get; init; }

    /// <summary>Injury news: players ruled out or doubtful, one line each.</summary>
    public IReadOnlyList<string> HomeNews { get; init; } = [];

    public IReadOnlyList<string> AwayNews { get; init; } = [];

    /// <summary>What the game means (docs/MATCH_ENGINE.md §12.9); empty once played.</summary>
    public IReadOnlyList<MatchStake> Stakes { get; init; } = [];
}

/// <summary>A match in progress: the fixture and its simulation. The UI drives the simulation, then saves the session.</summary>
public sealed class MatchSession
{
    internal MatchSession(Fixture fixture, string competition, MatchSimulation simulation)
    {
        Fixture = fixture;
        Competition = competition;
        Simulation = simulation;
    }

    public Fixture Fixture { get; }

    public string Competition { get; }

    public MatchSimulation Simulation { get; }

    public bool IsSaved { get; internal set; }
}

/// <summary>One player's line of a stored box score.</summary>
/// <param name="FaceUrl">The player's face image URL, if any (docs/PLAYER_MODEL.md "Face image").</param>
public sealed record BoxScoreLine(PlayerId PlayerId, string Player, BoxScore BoxScore, string? FaceUrl = null);

/// <summary>A stored match: result, box scores of both teams and team statistics.</summary>
public sealed record MatchReport(
    Match Match,
    Fixture Fixture,
    string Competition,
    Club Home,
    Club Away,
    IReadOnlyList<BoxScoreLine> HomeLines,
    IReadOnlyList<BoxScoreLine> AwayLines)
{
    public TeamStatistics HomeStatistics => TeamStatistics.From(HomeLines.Select(l => l.BoxScore));

    /// <summary>The coaches' tactical decisions and situational plays (Step 27).</summary>
    public IReadOnlyList<TacticalNote> TacticalNotes => Match.TacticalNotes;

    public TeamStatistics AwayStatistics => TeamStatistics.From(AwayLines.Select(l => l.BoxScore));
}
