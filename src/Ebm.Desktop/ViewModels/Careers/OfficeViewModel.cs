using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Domain.Common;
using Ebm.Domain.Office;
using Ebm.Services.Office;

namespace Ebm.Desktop.ViewModels.Careers;

/// <summary>A board objective as the office shows it.</summary>
public sealed record ObjectiveRow(string Title, string Detail, string Progress, bool IsGood);

/// <summary>A job offer with its buttons' target.</summary>
public sealed record OfferRow(JobOfferLine Line)
{
    public string Club => $"{Line.Club.Name} ({Line.League})";

    public string Detail => $"Reputation {Line.Club.Reputation} · expires {Line.Offer.ExpiresOn.ToString("d MMM", CultureInfo.CurrentCulture)}";

    public string Reason => Line.Offer.Reason;
}

/// <summary>An answer button of a press question.</summary>
public sealed record AnswerButton(PressTopic Topic, PressTone Tone, string Answer, string Effect);

public sealed record QuestionRow(string Question, IReadOnlyList<AnswerButton> Answers);

public sealed record PromiseRow(string Player, string Promise, string Due, string Played);

/// <summary>
/// The manager's office (docs/OFFICE.md): the board's confidence and objectives, job offers (and the sack), today's
/// press conference and the open promises of minutes.
/// </summary>
public sealed partial class OfficeViewModel(IOfficeService office, Func<Task> reloadAll) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCareer))]
    private string _title = "Start a career to open your office.";

    [ObservableProperty]
    private int _confidence;

    [ObservableProperty]
    private string _mood = string.Empty;

    [ObservableProperty]
    private string _boardText = string.Empty;

    [ObservableProperty]
    private bool _isAtRisk;

    [ObservableProperty]
    private bool _isSacked;

    [ObservableProperty]
    private IReadOnlyList<ObjectiveRow> _objectives = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOffers))]
    private IReadOnlyList<OfferRow> _offers = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPress))]
    private IReadOnlyList<QuestionRow> _questions = [];

    [ObservableProperty]
    private string _pressTitle = "No press conference today.";

    [ObservableProperty]
    private string _lastReaction = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<PromiseRow> _promises = [];

    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _isError;

    public bool HasCareer { get; private set; }

    public bool HasOffers => Offers.Count > 0;

    public bool HasPress => Questions.Count > 0;

    public async Task RefreshAsync()
    {
        var board = await office.GetBoardAsync();
        HasCareer = board is not null;
        if (board is null)
        {
            Title = "Start a career to open your office.";
            Objectives = [];
            Offers = [];
            Questions = [];
            Promises = [];
            return;
        }

        var career = board.Career;
        Title = $"{career.ManagerName} · head coach of {board.Club.Name}";
        Confidence = board.Confidence;
        Mood = board.Mood;
        IsAtRisk = board.IsAtRisk;
        IsSacked = career.IsSacked;
        BoardText = career.IsSacked
            ? "The board has sacked you. Accept one of the offers below to carry on your career."
            : string.Create(CultureInfo.CurrentCulture, $"Board confidence {board.Confidence}/100 · your reputation {career.ManagerReputation}/100 · {board.GamesInCharge} games in charge since {career.JoinedClubOn:d MMM yyyy}");
        Objectives = [.. board.Objectives.Select(o => new ObjectiveRow(o.Title, o.Detail, Progress(o.Progress), o.Progress is ObjectiveProgress.OnTrack or ObjectiveProgress.Met))];
        Offers = [.. (await office.GetJobOffersAsync()).Select(l => new OfferRow(l))];
        var press = await office.GetPressConferenceAsync();
        PressTitle = press?.Title ?? "No press conference today.";
        Questions = press is null
            ? []
            : [.. press.Questions.Select(q => new QuestionRow(q.Question, [.. q.Options.Select(o => new AnswerButton(q.Topic, o.Tone, o.Answer, o.Effect.Describe()))]))];
        Promises = [.. (await office.GetPromisesAsync()).Select(p => new PromiseRow(
            p.Player,
            $"{p.Talk.PromisedMinutes} min a game",
            p.Talk.DueOn?.ToString("d MMM", CultureInfo.CurrentCulture) ?? string.Empty,
            p.MinutesSince is { } m ? m.ToString("0.0", CultureInfo.CurrentCulture) : "–"))];
    }

    [RelayCommand]
    private Task AnswerAsync(AnswerButton? button) => RunAsync(async () =>
    {
        if (button is null)
        {
            return null;
        }

        var result = await office.AnswerAsync(button.Topic, button.Tone);
        LastReaction = $"{result.Reaction} ({result.Effect.Describe()})";
        return null;
    });

    [RelayCommand]
    private Task AcceptOfferAsync(OfferRow? row) => RunAsync(async () =>
    {
        if (row is null)
        {
            return null;
        }

        await office.AcceptOfferAsync(row.Line.Offer.Id);
        return $"You are the new head coach of {row.Line.Club.Name}. Good luck!";
    });

    [RelayCommand]
    private Task DeclineOfferAsync(OfferRow? row) => RunAsync(async () =>
    {
        if (row is null)
        {
            return null;
        }

        await office.DeclineOfferAsync(row.Line.Offer.Id);
        return $"You turned down {row.Line.Club.Name}.";
    });

    private static string Progress(ObjectiveProgress progress) => progress switch
    {
        ObjectiveProgress.OnTrack => "On track",
        ObjectiveProgress.Behind => "Behind",
        ObjectiveProgress.Met => "Met",
        _ => "Missed",
    };

    private async Task RunAsync(Func<Task<string?>> action)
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
