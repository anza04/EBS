using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Competitions;
using Ebm.Domain.Competitions.Engine;
using Ebm.Domain.Matches;
using Ebm.Domain.Medical;
using Ebm.Domain.Players;
using Ebm.Services.Careers;
using Ebm.Services.Competitions;
using Ebm.Services.Data;
using Ebm.Services.Import;

namespace Ebm.Desktop.ViewModels.Careers;

/// <summary>A row of a standings table.</summary>
public sealed record StandingLine(int Position, string Club, int Played, int Won, int Lost, int PointsFor, int PointsAgainst, int Points, bool IsUser)
{
    public string Difference => (PointsFor - PointsAgainst).ToString("+0;-0;0", CultureInfo.InvariantCulture);

    public string Name => IsUser ? $"► {Club}" : Club;
}

/// <summary>A way to start a career: the season start, or standings at a date (a bundled template or a file the user chose).</summary>
public sealed record StandingsOption(string Label, StartingStandings? Standings, string? Path)
{
    public static StandingsOption SeasonStart { get; } = new("Season start (one week before the first game)", null, null);

    public static StandingsOption From(string? path, StartingStandings standings) => new(
        $"Standings of {standings.Date.ToString("d MMM yyyy", CultureInfo.InvariantCulture)} · {standings.Rows.Select(r => r.Competition.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()} league(s)"
            + (path is null ? " (your file)" : string.Empty),
        standings,
        path);

    public override string ToString() => Label;
}

/// <summary>A line of the calendar news (results and events of the days just processed).</summary>
public sealed record NewsLine(string Date, string Text);

/// <summary>
/// The career screen (Step 12): start a career, move through the calendar, play the club's matches (instantly here or
/// live in the match centre), follow the standings, review the season and start the next one.
/// </summary>
public sealed partial class CareerViewModel : ObservableObject
{
    private readonly ICareerService _careers;
    private readonly ICompetitionService _competitions;
    private readonly EditorLookups _lookups;
    private readonly Func<Task> _reloadAll;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCareer), nameof(NoCareer))]
    private CareerState? _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RealLeaguesLabel))]
    private IReadOnlyList<CareerClubOption> _clubOptions = [];

    [ObservableProperty]
    private CareerClubOption? _selectedClub;

    [ObservableProperty]
    private string _managerName = "Manager";

    /// <summary>Standings at a date to start from (docs/SEASON_LIFECYCLE.md §8); <c>null</c> = the start of the season.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StandingsSummary))]
    private StartingStandings? _startingStandings;

    /// <summary>The ways to start: the season start, then the bundled standings templates and a file the user chose.</summary>
    [ObservableProperty]
    private IReadOnlyList<StandingsOption> _standingsOptions = [StandingsOption.SeasonStart];

    [ObservableProperty]
    private StandingsOption? _selectedStandings = StandingsOption.SeasonStart;

    /// <summary>The roster moves the dataset holds for the rest of the season do not happen (docs/SEASON_LIFECYCLE.md §9).</summary>
    [ObservableProperty]
    private bool _skipStoredRosterMoves;

    /// <summary>Asks for a standings file and reads it; <c>null</c> when cancelled. Not set: the option is hidden.</summary>
    public Func<StartingStandings?>? PickStandings { get; init; }

    /// <summary>Standings files shipped with the game (<c>data/templates/standings*.csv</c>), offered as starts.</summary>
    public IReadOnlyList<string> StandingsTemplates { get; init; } = [];

    /// <summary>Reads a standings file; needed for <see cref="StandingsTemplates"/>.</summary>
    public Func<string, StartingStandings>? ReadStandings { get; init; }

    public bool CanPickStandings => PickStandings is not null || (ReadStandings is not null && StandingsTemplates.Count > 0);

    public bool CanBrowseStandings => PickStandings is not null;

    /// <summary>Replaces the game database with the bundled real leagues dataset. Not set: the option is hidden.</summary>
    public Func<Task<ImportReport>>? LoadRealLeagues { get; init; }

    /// <summary>Asks the user to confirm; not set = confirmed.</summary>
    public Func<string, bool>? Confirm { get; init; }

    public bool CanLoadRealLeagues => LoadRealLeagues is not null;

    public string RealLeaguesLabel => ClubOptions.Count == 0 ? "Use the real leagues 2026-27" : "Replace with the real leagues 2026-27";

    public string StandingsSummary => StartingStandings is { } s
        ? $"Starts on {Format(s.Date)} from the standings of {s.Rows.Select(r => r.Competition.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()} league(s), {s.Rows.Count} clubs."
        : "Starts one week before the season.";

    [ObservableProperty]
    private IReadOnlyList<CareerCompetition> _competitionsList = [];

    [ObservableProperty]
    private CareerCompetition? _selectedCompetition;

    [ObservableProperty]
    private IReadOnlyList<StandingLine> _standings = [];

    [ObservableProperty]
    private IReadOnlyList<NewsLine> _news = [];

    /// <summary>The selected cup: byes, ties round by round, the winner and the cup's past winners.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCup))]
    private IReadOnlyList<NewsLine> _cupLines = [];

    public bool HasCup => CupLines.Count > 0;

    [ObservableProperty]
    private IReadOnlyList<ClubSeasonRecord> _history = [];

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _nextMatch = string.Empty;

    [ObservableProperty]
    private bool _assistantManages;

    private bool _refreshing;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _isError;

    public CareerViewModel(ICareerService careers, ICompetitionService competitions, EditorLookups lookups, Func<Task> reloadAll)
    {
        ArgumentNullException.ThrowIfNull(careers);
        ArgumentNullException.ThrowIfNull(competitions);
        ArgumentNullException.ThrowIfNull(lookups);
        ArgumentNullException.ThrowIfNull(reloadAll);
        _careers = careers;
        _competitions = competitions;
        _lookups = lookups;
        _reloadAll = reloadAll;
    }

    /// <summary>Selects <paramref name="club"/> as the club to start a career with, when it is one of the options.</summary>
    public void PreselectClub(ClubId club)
    {
        if (ClubOptions.FirstOrDefault(o => o.Club.Id == club) is { } option)
        {
            SelectedClub = option;
        }
    }

    public bool HasCareer => State is not null;

    public bool NoCareer => State is null;

    public async Task RefreshAsync()
    {
        State = await _careers.LoadAsync();
        if (State is null)
        {
            var keep = SelectedClub?.Club.Id;
            ClubOptions = await _careers.GetClubOptionsAsync();
            SelectedClub = ClubOptions.FirstOrDefault(o => o.Club.Id == keep) ?? ClubOptions.FirstOrDefault();
            Summary = ClubOptions.Count == 0
                ? CanLoadRealLeagues ? "Load the real leagues to start a career, or import your own dataset (Import tab)." : "Import a dataset with a season and league entries to start a career."
                : "Choose a club to manage.";
            LoadStandingsTemplates();
            NextMatch = string.Empty;
            CompetitionsList = [];
            Standings = [];
            History = [];
            await LoadInboxAsync();
            return;
        }

        var state = State;
        _refreshing = true;
        AssistantManages = state.Career.AssistantManages;
        _refreshing = false;
        Summary = $"{state.Career.ManagerName} · {state.Club.Name} · Season {state.Season.Name} · {Format(state.Today)}"
            + (state.SeasonComplete ? " · Season complete" : string.Empty);
        NextMatch = state.NextFixture is { } next
            ? $"{(next.Fixture.Date <= state.Today ? "Today" : "Next match")}: {Format(next.Fixture.Date)} · {next.HomeClub} – {next.AwayClub}"
                + next.Fixture.Stage switch
                {
                    FixtureStage.Playoffs => $" (playoffs, round {next.Fixture.Round}, game {next.Fixture.GameNumber})",
                    FixtureStage.PlayIn => $" (play-in, round {next.Fixture.Round})",
                    FixtureStage.SecondPhase => $" (second phase, round {next.Fixture.Round})",
                    FixtureStage.CupGroup => $" (cup group stage, round {next.Fixture.Round})",
                    FixtureStage.Cup => $" (cup, round {next.Fixture.Round}{(next.Fixture.GameNumber == 2 ? ", second leg" : string.Empty)})",
                    _ => string.Empty,
                }
            : state.SeasonComplete ? "The season is over: review it and start the next one." : "No match scheduled.";
        var keepCompetition = SelectedCompetition?.Competition.Id;
        CompetitionsList = state.Competitions;
        SelectedCompetition = CompetitionsList.FirstOrDefault(c => c.Competition.Id == keepCompetition)
            ?? CompetitionsList.FirstOrDefault(c => c.UserClubEntered)
            ?? CompetitionsList.FirstOrDefault();
        await LoadStandingsAsync();
        History = await _careers.GetClubHistoryAsync(state.Club.Id);
        await LoadInboxAsync();
    }

    async partial void OnAssistantManagesChanged(bool value)
    {
        if (_refreshing || State is null || State.Career.AssistantManages == value)
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _careers.SetAssistantAsync(value);
            await _reloadAll();
            return value
                ? "Your assistant manages the club and plays its matches until you take over again."
                : "You manage the club again.";
        });
    }

    async partial void OnSelectedCompetitionChanged(CareerCompetition? value) => await LoadStandingsAsync();

    private async Task LoadStandingsAsync()
    {
        if (State is not { } state || SelectedCompetition is not { } competition)
        {
            Standings = [];
            CupLines = [];
            return;
        }

        if (competition.Competition.Type == CompetitionType.Cup)
        {
            await LoadCupAsync(state, competition.Competition);
            return;
        }

        CupLines = [];
        var rows = await _competitions.GetStandingsAsync(competition.Competition.Id, state.Season.Id);
        Standings =
        [
            .. rows.Select(r => new StandingLine(r.Position, _lookups.ClubName(r.ClubId), r.Played, r.Won, r.Lost, r.PointsFor, r.PointsAgainst, r.Points, r.ClubId == state.Club.Id)),
        ];
    }

    /// <summary>A cup: its group tables as standings, its ties and past winners as lines.</summary>
    private async Task LoadCupAsync(CareerState state, Competition competition)
    {
        var cup = await _competitions.GetCupAsync(competition.Id, state.Season.Id);
        Standings =
        [
            .. cup.Groups.SelectMany(g => g.Rows.Select(r => new StandingLine(
                r.Position, $"{g.Name} · {_lookups.ClubName(r.ClubId)}", r.Played, r.Won, r.Lost, r.PointsFor, r.PointsAgainst, r.Points, r.ClubId == state.Club.Id))),
        ];
        string Name(ClubId id) => _lookups.ClubName(id);
        string Tie(CupTie t) => $"{Name(t.First)} – {Name(t.Second)}"
            + (t.Games.Any(g => g.IsPlayed) ? $": {string.Join(", ", t.Games.Where(g => g.IsPlayed).Select(g => $"{g.HomeScore}–{g.AwayScore}"))}" : string.Empty)
            + (t.Legs == 2 && t.IsDecided ? $" (aggregate {t.FirstPoints}–{t.SecondPoints})" : string.Empty)
            + (t.Winner is { } w ? $" → {Name(w)}" : string.Empty);
        var history = await _competitions.GetHistoryAsync(competition.Id);
        CupLines =
        [
            .. cup.Byes.Count > 0 ? [new NewsLine("Byes", string.Join(", ", cup.Byes.Select(Name)))] : Array.Empty<NewsLine>(),
            .. cup.Ties.Select(t => new NewsLine(t.RoundName, Tie(t))),
            new NewsLine("Winner", cup.Winner is { } winner ? Name(winner) : cup.Phase == CompetitionPhase.Registration ? "Not drawn yet" : "To be decided"),
            .. history.Where(h => h.Champion is not null).Select(h => new NewsLine(h.Season.Name, $"{Name(h.Champion!.Value)} (runner-up {Name(h.RunnerUp!.Value)})")),
        ];
    }

    [RelayCommand]
    private Task StartCareerAsync() => RunAsync(async () =>
    {
        if (SelectedClub is not { } option)
        {
            return "Choose a club first.";
        }

        await _careers.StartAsync(option.Club.Id, ManagerName, StartingStandings, SkipStoredRosterMoves);
        await _reloadAll();
        return $"Career started with {option.Club.Name}.";
    });

    partial void OnSelectedStandingsChanged(StandingsOption? value) => StartingStandings = value?.Standings;

    /// <summary>Offers the bundled templates that read (a bad one is left out), keeping a file the user chose.</summary>
    private void LoadStandingsTemplates()
    {
        if (ReadStandings is null)
        {
            return;
        }

        var options = new List<StandingsOption> { StandingsOption.SeasonStart };
        foreach (var path in StandingsTemplates)
        {
            try
            {
                options.Add(StandingsOption.From(path, ReadStandings(path)));
            }
            catch (DomainException)
            {
            }
        }

        var keep = SelectedStandings;
        if (keep is { Standings: not null } && options.All(o => o.Path != keep.Path))
        {
            options.Add(keep);
        }

        StandingsOptions = options;
        SelectedStandings = options.FirstOrDefault(o => o.Path == keep?.Path) ?? StandingsOption.SeasonStart;
    }

    [RelayCommand]
    private Task ChooseStandingsAsync() => RunAsync(() =>
    {
        if (PickStandings?.Invoke() is { } standings)
        {
            var option = StandingsOption.From(null, standings);
            StandingsOptions = [.. StandingsOptions.Where(o => o.Path is not null || o.Standings is null), option];
            SelectedStandings = option;
        }

        return Task.FromResult<string?>(null);
    });

    [RelayCommand]
    private Task UseRealLeaguesAsync() => RunAsync(async () =>
    {
        if (LoadRealLeagues is null)
        {
            return null;
        }

        if (ClubOptions.Count > 0 && Confirm?.Invoke("The real leagues 2026-27 replace the dataset loaded now (saved games are kept). Continue?") == false)
        {
            return null;
        }

        var report = await LoadRealLeagues();
        await _reloadAll();
        return report.Committed
            ? "The real leagues 2026-27 are loaded: choose your club and how to start."
            : throw new DomainValidationException($"The real leagues could not be loaded: {report.Summary}");
    });

    [RelayCommand]
    private Task ContinueAsync() => RunAsync(async () =>
    {
        var report = await _careers.ContinueAsync();
        AddNews(report.Days);
        await _reloadAll();
        return report.StoppedBecause switch
        {
            CalendarStop.UserMatch => $"{report.Days.Count} day(s) played: your club plays today. Play the match here or live in the Matches tab.",
            CalendarStop.SeasonComplete => "The season is complete. Review the final standings, then start the next season.",
            CalendarStop.Sacked => "You have been sacked! Open the Office to choose one of your job offers.",
            _ => $"{report.Days.Count} day(s) played.",
        };
    });

    [RelayCommand]
    private Task AdvanceDayAsync() => RunAsync(async () =>
    {
        var day = await _careers.AdvanceDayAsync();
        AddNews([day]);
        await _reloadAll();
        return $"{Format(day.Date)} processed: {day.Results.Count} match(es).";
    });

    [RelayCommand]
    private Task PlayMatchAsync() => RunAsync(async () =>
    {
        var next = State?.NextFixture;
        var match = await _careers.PlayUserMatchAsync();
        await _reloadAll();
        return next is null ? "Match played." : $"Final: {next.HomeClub} {match.HomeScore}–{match.AwayScore} {next.AwayClub}{(match.IsForfeit ? " (forfeit)" : string.Empty)}.";
    });

    [RelayCommand]
    private Task ReviewSeasonAsync() => RunAsync(async () =>
    {
        var review = await _careers.GetSeasonReviewAsync();
        News =
        [
            .. review.Competitions.Select(c => new NewsLine(
                review.Season.Name,
                $"{c.Competition.Name}: champion {c.Champion}"
                + (c.Promoted.Count > 0 ? $"; promoted {string.Join(", ", c.Promoted)}" : string.Empty)
                + (c.Relegated.Count > 0 ? $"; relegated {string.Join(", ", c.Relegated)}" : string.Empty)
                + (c.UserPosition is { } p ? $"; your club finished {p}." : "."))),
            .. News,
        ];
        return $"Season {review.Season.Name} reviewed.";
    });

    [RelayCommand]
    private Task StartNextSeasonAsync() => RunAsync(async () =>
    {
        var state = await _careers.StartNextSeasonAsync();
        await _reloadAll();
        return $"Season {state.Season.Name} created: promotions and relegations applied, schedules generated. Continue through the offseason.";
    });

    private void AddNews(IEnumerable<GameDayReport> days)
    {
        var lines = new List<NewsLine>();
        foreach (var day in days)
        {
            var date = Format(day.Date);
            lines.AddRange(day.Results.Select(r => new NewsLine(date, $"{r.Competition}: {r.Home} {r.Score} {r.Away}")));
            if (day.DateChanges.Contracts.Expired > 0)
            {
                lines.Add(new NewsLine(date, $"{day.DateChanges.Contracts.Expired} contract(s) expired."));
            }

            var ai = day.Management;
            if (ai.Renewals + ai.Releases + ai.EmergencySignings > 0)
            {
                lines.Add(new NewsLine(date, $"AI clubs: {ai.Renewals} renewal(s), {ai.Releases} release(s), {ai.EmergencySignings} emergency signing(s)."));
            }

            if (day.TransferWindow is { } window)
            {
                lines.Add(new NewsLine(date, $"AI transfer window: {window.Clubs.Sum(c => c.Transactions)} move(s)."));
            }

            if (day.Development is { PlayersDeveloped: > 0 } development)
            {
                lines.Add(new NewsLine(date, $"Training week: {development.Improved} player(s) improved, {development.Declined} declined."));
            }

            if (day.Medical is { Injuries.Count: > 0 } medical)
            {
                var own = State?.Club.Id;
                lines.AddRange(medical.Injuries.Where(i => i.ClubId is { } club && club == own).Select(i => new NewsLine(
                    date,
                    $"Injury: {i.Player}, {InjuryCatalog.Of(i.Type).Name.ToLowerInvariant()} ({PlayerCatalog.DisplayName(i.Severity).ToLowerInvariant()}, {(i.Aggravated ? "aggravated" : PlayerCatalog.DisplayName(i.Source).ToLowerInvariant())}), expected back {i.EstimatedReturn.ToString("d MMM", CultureInfo.CurrentCulture)}.")));
                if (medical.Injuries.Count(i => i.ClubId is not { } club || club != own) is > 0 and var others)
                {
                    lines.Add(new NewsLine(date, $"Other clubs: {others} new injury report(s)."));
                }
            }

            if (day.Chemistry is { Conflicts.Count: > 0 } chemistry)
            {
                var own = State?.Club.Id;
                lines.AddRange(chemistry.Conflicts.Where(c => c.ClubId == own).Select(c => new NewsLine(
                    date,
                    $"Dressing room: {c.Player} is unhappy with his playing time{(c.Rival is { } rival ? $" and has fallen out with {rival}" : string.Empty)}.")));
            }

            if (day.SeasonEnd is { Retired.Count: > 0 } seasonEnd)
            {
                lines.Add(new NewsLine(date, $"{seasonEnd.Retired.Count} player(s) retired: {string.Join(", ", seasonEnd.Retired.Take(5).Select(r => $"{r.Name} ({r.Age})"))}{(seasonEnd.Retired.Count > 5 ? ", …" : string.Empty)}."));
            }
        }

        lines.Reverse();
        News = [.. lines.Concat(News).Take(300)];
    }

    private static string Format(DateOnly date) => date.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);

    private async Task RunAsync(Func<Task<string?>> action)
    {
        try
        {
            Message = await action();
            IsError = false;
        }
        catch (DomainException ex)
        {
            Message = ex.Message;
            IsError = true;
        }
        catch (DataConstraintException ex)
        {
            Message = ex.Message;
            IsError = true;
        }
    }
}
