using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Desktop.ViewModels.Players;
using Ebm.Domain.Common;
using Ebm.Domain.Development;
using Ebm.Domain.Players;
using Ebm.Services.Office;

namespace Ebm.Desktop.ViewModels.Careers;

/// <summary>A youth or young first-team player in the academy screen.</summary>
public sealed class AcademyRow(AcademyPlayer p)
{
    public PlayerId Id => p.Player.Id;

    public string Name => p.Player.FullName;

    public int Age => p.Age;

    public string Position => PlayerCatalog.DisplayName(p.Player.Position);

    public int Overall => p.Overall;

    public string Potential => new string('★', p.Stars) + new string('☆', 5 - p.Stars);

    public string Mentor => p.Mentor ?? "—";

    public int Morale => p.Player.Morale;

    public string? FaceUrl => p.Player.FaceUrl;

    public string FaceInitials => PlayerFaceText.Initials(p.Player.FullName);
}

/// <summary>
/// The youth academy (docs/OFFICE.md §6): the youth squad and the young first-team players, promotions and demotions,
/// mentors and the academy's budget level.
/// </summary>
public sealed partial class AcademyViewModel(IAcademyService academy, Func<Task> reloadAll) : ObservableObject
{
    [ObservableProperty]
    private string _title = "Start a career to run your academy.";

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<AcademyRow> _youth = [];

    [ObservableProperty]
    private IReadOnlyList<AcademyRow> _young = [];

    [ObservableProperty]
    private AcademyRow? _selectedYouth;

    [ObservableProperty]
    private AcademyRow? _selectedYoung;

    [ObservableProperty]
    private IReadOnlyList<Option<PlayerId>> _mentors = [];

    [ObservableProperty]
    private PlayerId? _selectedMentor;

    [ObservableProperty]
    private AcademyLevel? _level;

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _isError;

    private bool _loading;

    public IReadOnlyList<Option<AcademyLevel>> Levels { get; } =
    [
        new(AcademyLevel.Basic, "Basic: no cost, one prospect a year, slower growth"),
        new(AcademyLevel.Standard, "Standard"),
        new(AcademyLevel.Elite, "Elite: an extra prospect, better potential, faster growth"),
    ];

    public async Task RefreshAsync()
    {
        var view = await academy.GetAcademyAsync();
        _loading = true;
        try
        {
            if (view is null)
            {
                Title = "Start a career to run your academy.";
                Summary = string.Empty;
                Youth = Young = [];
                Mentors = [];
                Level = null;
                return;
            }

            Title = $"{view.Club.Name} · youth academy";
            Level = view.Level;
            Summary = string.Create(
                CultureInfo.CurrentCulture,
                $"{view.Youth.Count} in the youth squad · first team {view.FirstTeamPlayers}/{view.MaxFirstTeam} · academy costs {view.MonthlyCost:N0} € a month · youth cup every {AcademyRules.CupDay} April");
            Youth = [.. view.Youth.Select(p => new AcademyRow(p))];
            Young = [.. view.YoungFirstTeam.Select(p => new AcademyRow(p))];
            Mentors = [new(default, "— no mentor —"), .. view.Mentors.Select(m => new Option<PlayerId>(m.Id, $"{m.Name} ({m.Age}) · leadership {m.Leadership} · work rate {m.WorkRate}{(m.Protege is { } p ? $" · mentoring {p}" : string.Empty)}"))];
        }
        finally
        {
            _loading = false;
        }
    }

    async partial void OnLevelChanged(AcademyLevel? value)
    {
        if (_loading || value is not { } level)
        {
            return;
        }

        await RunAsync(async () =>
        {
            await academy.SetLevelAsync(level);
            return $"Academy level set to {level}.";
        });
    }

    [RelayCommand]
    private Task PromoteAsync() => RunAsync(async () =>
    {
        var row = SelectedYouth ?? throw new DomainValidationException("Choose a youth player.");
        await academy.PromoteAsync(row.Id);
        return $"{row.Name} joins the first team (on the bench). Set his role in the tactics screen.";
    });

    [RelayCommand]
    private Task SendDownAsync() => RunAsync(async () =>
    {
        var row = SelectedYoung ?? throw new DomainValidationException("Choose a young first-team player.");
        await academy.SendDownAsync(row.Id);
        return $"{row.Name} goes back to the youth team.";
    });

    [RelayCommand]
    private Task AssignMentorAsync() => RunAsync(async () =>
    {
        var row = SelectedYouth ?? SelectedYoung ?? throw new DomainValidationException("Choose the young player to mentor.");
        PlayerId? mentor = SelectedMentor is { } id && id != default ? id : null;
        await academy.SetMentorAsync(row.Id, mentor);
        return mentor is null ? $"{row.Name} no longer has a mentor." : $"{row.Name} has a new mentor.";
    });

    partial void OnSelectedYouthChanged(AcademyRow? value)
    {
        if (value is not null)
        {
            SelectedYoung = null;
        }
    }

    partial void OnSelectedYoungChanged(AcademyRow? value)
    {
        if (value is not null)
        {
            SelectedYouth = null;
        }
    }

    private async Task RunAsync(Func<Task<string>> action)
    {
        try
        {
            var done = await action();
            await reloadAll();
            Message = done;
            IsError = false;
        }
        catch (DomainException ex)
        {
            Message = ex.Message;
            IsError = true;
        }
    }
}
