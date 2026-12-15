using CommunityToolkit.Mvvm.ComponentModel;
using Ebm.Domain.Competitions;
using Ebm.Domain.Seasons;
using Ebm.Services.Matches;

namespace Ebm.Desktop.ViewModels.Matches;

/// <summary>The career's competitions: the season and the competitions the user's club plays in.</summary>
public sealed record CompetitionFocus(SeasonId Season, IReadOnlySet<CompetitionId> Competitions);

/// <summary>With a career running, the match centre lists only the career club's competitions of the season.</summary>
public sealed partial class MatchCenterViewModel
{
    private CompetitionFocus? _focus;

    /// <summary>Show every competition, not only the career club's.</summary>
    [ObservableProperty]
    private bool _showAllCompetitions;

    public bool HasFocus => _focus is not null;

    /// <summary>Set by the shell after the career loads; <c>null</c> without a career.</summary>
    public CompetitionFocus? Focus
    {
        get => _focus;
        set
        {
            _focus = value;
            OnPropertyChanged(nameof(HasFocus));
        }
    }

    private IReadOnlyList<CompetitionSeason> Focused(IReadOnlyList<CompetitionSeason> all)
    {
        if (_focus is not { } focus || ShowAllCompetitions)
        {
            return all;
        }

        var mine = all.Where(c => c.Season.Id == focus.Season && focus.Competitions.Contains(c.Competition.Id))
            .OrderBy(c => c.Competition.Type != CompetitionType.League)
            .ToList();
        return mine.Count > 0 ? mine : all;
    }

    async partial void OnShowAllCompetitionsChanged(bool value) => await RefreshAsync();
}
