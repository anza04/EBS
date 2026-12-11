using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Domain.Common;
using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;

namespace Ebm.Desktop.ViewModels.Matches;

/// <summary>Team talks in the managed side's timeouts and between periods (docs/MATCH_ENGINE.md §12.4).</summary>
public sealed partial class MatchCenterViewModel
{
    [ObservableProperty]
    private TeamTalk? _selectedTalk = TeamTalk.StayCalm;

    [ObservableProperty]
    private IReadOnlyList<Option<PlayerId>> _talkTargets = [];

    [ObservableProperty]
    private PlayerId? _talkTarget;

    [ObservableProperty]
    private bool _canTalk;

    [ObservableProperty]
    private string _talkStatus = string.Empty;

    public IReadOnlyList<Option<TeamTalk>> Talks { get; } =
    [
        new(TeamTalk.PushPace, "Push the pace"),
        new(TeamTalk.LockDown, "Lock down a player"),
        new(TeamTalk.StayCalm, "Stay calm"),
        new(TeamTalk.GetAngry, "Get angry"),
    ];

    [RelayCommand]
    private Task GiveTalkAsync() => Intervene((sim, side) =>
    {
        var talk = SelectedTalk ?? throw new DomainValidationException("Choose a team talk.");
        sim.GiveTeamTalk(side, talk, talk == TeamTalk.LockDown ? TalkTarget : null);
        return $"Team talk given: {TalkName(talk)}.";
    });

    private void UpdateTalks(MatchSimulation sim)
    {
        if (ManagedTeam is not { } side)
        {
            TalkTargets = [];
            CanTalk = false;
            TalkStatus = string.Empty;
            return;
        }

        var keep = TalkTarget;
        TalkTargets = [.. sim.OnCourt(side.Other()).Select(l => new Option<PlayerId>(l.Player.Id, $"{l.Player.FullName} · {l.Points} pts"))];
        TalkTarget = TalkTargets.FirstOrDefault(t => t.Id == keep)?.Id;
        CanTalk = sim.CanGiveTeamTalk(side);
        TalkStatus = CanTalk
            ? "Ready: give a team talk."
            : sim.ActiveTalk(side) is { } active
                ? $"Active: {TalkName(active)}."
                : "After a timeout or between quarters.";
    }

    private string TalkName(TeamTalk talk) => Talks.FirstOrDefault(t => t.Id == talk)?.Name ?? talk.ToString();
}
