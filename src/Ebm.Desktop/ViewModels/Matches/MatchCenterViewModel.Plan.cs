using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Desktop.ViewModels.Players;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Matches;
using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;
using Ebm.Services.Matches;

namespace Ebm.Desktop.ViewModels.Matches;

/// <summary>
/// Match preparation on the pre-game card (docs/MATCH_ENGINE.md §13–14): the scouting report, the game plan for the
/// managed side, the referees; arguing with the referees live; the plan's review after the game.
/// </summary>
public sealed partial class MatchCenterViewModel
{
    private IReadOnlyList<InfoLine> _planReview = [];

    [ObservableProperty]
    private bool _showPlan;

    [ObservableProperty]
    private IReadOnlyList<string> _scoutingLines = [];

    [ObservableProperty]
    private string _refereesText = string.Empty;

    [ObservableProperty]
    private string _planAdvice = string.Empty;

    [ObservableProperty]
    private string _planStatus = string.Empty;

    [ObservableProperty]
    private GamePlanFocus? _planFocus1;

    [ObservableProperty]
    private GamePlanFocus? _planFocus2;

    [ObservableProperty]
    private PlayerId? _planStar;

    [ObservableProperty]
    private IReadOnlyList<Option<PlayerId>> _planStars = [];

    [ObservableProperty]
    private bool _canArgue;

    /// <summary>Match preparation; without it the card shows no plan (the match still gets the assistant's plan and referees).</summary>
    public IGamePlanService? Plans { get; init; }

    public IReadOnlyList<Option<GamePlanFocus>> PlanFocuses { get; } =
    [
        new(null, "— none —"),
        .. Enum.GetValues<GamePlanFocus>().Select(f => new Option<GamePlanFocus>(f, GamePlans.Name(f))),
    ];

    private ClubId? PlanClub => _preview is null || ManagedTeam is not { } side ? null
        : side == TeamSide.Home ? _preview.Fixture.HomeClubId : _preview.Fixture.AwayClubId;

    async partial void OnManagedChanged(ManagedSide value)
    {
        if (!InProgress && _preview is not null)
        {
            await LoadPlanAsync();
        }
    }

    private async Task LoadPlanAsync()
    {
        ShowPlan = false;
        ScoutingLines = [];
        RefereesText = PlanAdvice = PlanStatus = string.Empty;
        if (Plans is null || _preview is null)
        {
            return;
        }

        var crew = await Plans.RefereesAsync(_preview.Fixture);
        RefereesText = crew.Referees.Count == 0 ? string.Empty : $"Referees: {crew.Names} · {crew.Tendency}";
        if (PlanClub is not { } club || await Plans.GetPreparationAsync(_preview.Fixture.Id, club) is not { } prep)
        {
            return;
        }

        ScoutingLines = [.. prep.Report.Lines()];
        PlanStars = [.. prep.Opponents.Select(p => new Option<PlayerId>(p.Id, p.Games > 0 ? $"{p.Name} · {p.Points:0.0} ppg" : p.Name))];
        var plan = prep.Plan;
        PlanFocus1 = plan.Focuses.Count > 0 ? plan.Focuses[0] : null;
        PlanFocus2 = plan.Focuses.Count > 1 ? plan.Focuses[1] : null;
        PlanStar = plan.Star ?? prep.Report.Star?.Id;
        PlanAdvice = $"Assistant's advice: {Describe(prep.Recommended)} · preparation {prep.Power:P0} (head coach's tactical knowledge)";
        PlanStatus = prep.Chosen is null ? "Using the assistant's plan." : $"Your plan: {Describe(prep.Chosen)}.";
        ShowPlan = true;
    }

    private static string Describe(GamePlan plan) => plan.IsEmpty ? "no plan" : string.Join(" + ", plan.Focuses.Select(GamePlans.Name));

    [RelayCommand]
    private Task ApplyPlanAsync() => RunAsync(async () =>
    {
        var club = PlanClub ?? throw new DomainValidationException("Choose the side you manage.");
        var plans = Plans ?? throw new DomainValidationException("Game plans are not available.");
        GamePlanFocus[] focuses = [.. new[] { PlanFocus1, PlanFocus2 }.OfType<GamePlanFocus>().Distinct()];
        plans.SetPlan(_preview!.Fixture.Id, club, new GamePlan(focuses, focuses.Contains(GamePlanFocus.StopStar) ? PlanStar : null));
        await LoadPlanAsync();
        return "Game plan set for this game.";
    });

    [RelayCommand]
    private Task UseAssistantPlanAsync() => RunAsync(async () =>
    {
        var club = PlanClub ?? throw new DomainValidationException("Choose the side you manage.");
        var plans = Plans ?? throw new DomainValidationException("Game plans are not available.");
        var prep = await plans.GetPreparationAsync(_preview!.Fixture.Id, club) ?? throw new DomainValidationException("The fixture no longer exists.");
        plans.SetPlan(prep.Fixture.Id, club, prep.Recommended);
        await LoadPlanAsync();
        return "The assistant's plan is set.";
    });

    [RelayCommand]
    private Task ArgueAsync() => Intervene((sim, side) => sim.ArgueCall(side)
        ? "Technical foul on your bench! One free throw for them, but your players are fired up."
        : "The referees heard you out: the next calls may go your way.");

    private void UpdateArgue(MatchSimulation sim) => CanArgue = ManagedTeam is { } side && sim.CanArgue(side);

    /// <summary>After the final buzzer: how each point of the managed side's plan went, for the report.</summary>
    private async Task ReviewPlanAsync(MatchSession session)
    {
        _planReview = [];
        if (Plans is null || ManagedTeam is not { } side)
        {
            return;
        }

        var club = session.Simulation.Setup.Sheet(side).ClubId;
        var verdicts = await Plans.ReviewAsync(session.Fixture, club, session.Simulation);
        _planReview = [.. verdicts.Select(v => new InfoLine($"Game plan · {GamePlans.Name(v.Focus)}", $"{(v.Worked ? "✔" : "✘")} {v.Text}"))];
    }
}
