using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Domain.Common;
using Ebm.Domain.Matches.Simulation;

namespace Ebm.Desktop.ViewModels.Matches;

/// <summary>
/// Decision points (docs/MATCH_ENGINE.md §12.8): the engine asks the managed side what to do at key moments. The card
/// appears once the court has shown the play that led to it; watch mode waits for the answer; moving on without
/// answering lets the moment pass.
/// </summary>
public sealed partial class MatchCenterViewModel
{
    private MatchDecision? _queuedDecision;
    private DispatcherTimer? _decisionTimer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDecision))]
    private MatchDecision? _decision;

    public bool HasDecision => Decision is not null;

    /// <summary>Waiting for an answer (shown) or for the court to finish the play (queued).</summary>
    private bool AwaitingDecision => Decision is not null || _queuedDecision is not null;

    [RelayCommand]
    private Task DecideAsync(DecisionOption? option) => Intervene((sim, side) =>
    {
        var choice = option ?? throw new DomainValidationException("Choose an option.");
        sim.Decide(side, choice.Choice);
        Decision = null;
        return $"Coach's call: {choice.Label}.";
    });

    private void UpdateDecision(MatchSimulation sim)
    {
        var pending = InProgress && ManagedTeam is { } side ? sim.PendingDecision(side) : null;
        if (pending is null)
        {
            Decision = _queuedDecision = null;
            return;
        }

        if (Decision?.Prompt == pending.Prompt || _queuedDecision?.Prompt == pending.Prompt)
        {
            return;
        }

        Decision = null;
        _queuedDecision = pending;
        RevealDecision();
        if (_queuedDecision is not null)
        {
            _decisionTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => RevealDecision(), Dispatcher.CurrentDispatcher);
            _decisionTimer.Start();
        }
    }

    /// <summary>Shows the queued decision once the court is idle.</summary>
    private void RevealDecision()
    {
        if (_queuedDecision is null || (Court.IsPlaying && !Court.IsPaused))
        {
            if (_queuedDecision is null)
            {
                _decisionTimer?.Stop();
            }

            return;
        }

        _decisionTimer?.Stop();
        Decision = _queuedDecision;
        _queuedDecision = null;
        Message = Decision.Title;
        IsError = false;
    }

    /// <summary>Moving on without answering: the moment passes.</summary>
    private void DismissDecision(MatchSimulation sim)
    {
        if (ManagedTeam is { } side && AwaitingDecision)
        {
            sim.DismissDecision(side);
        }

        Decision = _queuedDecision = null;
        _decisionTimer?.Stop();
    }
}
