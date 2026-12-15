using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ebm.Desktop.ViewModels.Editor;
using Ebm.Domain.Chemistry;
using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Office;
using Ebm.Domain.Players;
using Ebm.Services.Chemistry;
using Ebm.Services.Office;

namespace Ebm.Desktop.ViewModels.Chemistry;

/// <summary>One first-team player in the dressing room.</summary>
public sealed class DressingRoomRowViewModel(SquadMember member)
{
    public PlayerId Id => member.Place.Player.Id;

    public int Rank => member.Place.Rank;

    public string Name => member.Place.Player.FullName + (member.Place.IsCaptain ? " (C)" : member.Place.IsLeader ? " (L)" : string.Empty);

    public string Position => PlayerCatalog.DisplayName(member.Place.Player.Position);

    public string Role => PlayerCatalog.DisplayName(member.Place.Role);

    public string Expected => member.Place.ExpectedMinutes + (member.Promised ? " (promised)" : string.Empty);

    public string Recent => member.RecentMinutes is { } m ? m.ToString("0.0", CultureInfo.CurrentCulture) : "–";

    public string Satisfaction => member.Satisfaction == RoleSatisfaction.NotJudged ? "–" : PlayerCatalog.DisplayName(member.Satisfaction);

    public int Morale => member.Place.Player.Morale;

    public int Leadership => member.Place.LeaderScore;

    public string Conflict => member.InConflict ? "Unsettled" : string.Empty;
}

/// <summary>
/// The dressing room (Step 26, docs/CHEMISTRY.md): team chemistry of the current core and its components, the squad
/// hierarchy with expected and recent minutes, satisfaction, morale and leaders, and notable relationships. Read-only.
/// </summary>
public sealed partial class DressingRoomViewModel : ObservableObject
{
    private readonly IChemistryService _chemistry;

    [ObservableProperty]
    private ClubId? _clubId;

    [ObservableProperty]
    private string _title = "Choose a club";

    [ObservableProperty]
    private string _chemistryText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<DressingRoomRowViewModel> _players = [];

    [ObservableProperty]
    private IReadOnlyList<RelationshipLine> _relationships = [];

    public DressingRoomViewModel(IChemistryService chemistry, EditorLookups lookups)
    {
        ArgumentNullException.ThrowIfNull(chemistry);
        _chemistry = chemistry;
        Lookups = lookups;
    }

    public EditorLookups Lookups { get; }

    internal static string Describe(TeamChemistry c) =>
        string.Create(
            CultureInfo.CurrentCulture,
            $"Chemistry {c.Rating}/100 · morale {Signed(c.Morale)} · relationships {Signed(c.Relationships)} · leadership {Signed(c.Leadership)} · tactical fit {Signed(c.Tactical)}{(c.Conflicts > 0 ? $" · {c.Conflicts} unhappy in the core" : string.Empty)}");

    public async Task RefreshAsync()
    {
        var data = ClubId is { } id ? await _chemistry.GetClubChemistryAsync(id) : null;
        Title = data is null ? "Choose a club" : $"{data.Club.Name} · dressing room";
        ChemistryText = data is null
            ? string.Empty
            : $"{Describe(data.Chemistry)} · captain {data.Captain?.Place.Player.FullName ?? "none"} · {data.Members.Count(m => m.InConflict)} unsettled";
        Players = [.. (data?.Members ?? []).Select(m => new DressingRoomRowViewModel(m))];
        Relationships = data?.Relationships ?? [];
    }

    async partial void OnClubIdChanged(ClubId? value) => await RefreshAsync();

    // ---------------------------------------------------------------- one-on-one talks (docs/OFFICE.md §5)

    /// <summary>One-on-one talks with the career club's players; without it the panel stays hidden.</summary>
    public IOfficeService? Office { get; init; }

    public bool CanTalkToPlayers => Office is not null;

    [ObservableProperty]
    private DressingRoomRowViewModel? _selectedPlayer;

    [ObservableProperty]
    private string _talkInfo = "Select one of your players to talk to him.";

    [ObservableProperty]
    private string _talkReply = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<int> _promiseChoices = [];

    [ObservableProperty]
    private int? _promiseMinutes;

    [ObservableProperty]
    private bool _isTalkError;

    async partial void OnSelectedPlayerChanged(DressingRoomRowViewModel? value)
    {
        TalkReply = string.Empty;
        await LoadTalkAsync();
    }

    private async Task LoadTalkAsync()
    {
        if (Office is null || SelectedPlayer is not { } row || await Office.GetTalkAsync(row.Id) is not { } view)
        {
            TalkInfo = SelectedPlayer is null ? "Select one of your players to talk to him." : "You can only talk to players of the club you manage.";
            PromiseChoices = [];
            return;
        }

        var minutes = view.RecentMinutes is { } m ? m.ToString("0.0", CultureInfo.CurrentCulture) : "–";
        TalkInfo = $"{view.Player.FullName} · morale {view.Player.Morale} · expects {view.ExpectedMinutes} min, plays {minutes}"
            + (view.OpenPromise is { } p ? $" · promised {p.PromisedMinutes} min until {p.DueOn:d MMM}" : string.Empty)
            + (view.CanTalk ? string.Empty : $" · next talk from {view.NextTalk:d MMM}");
        PromiseChoices = view.PromiseChoices;
        PromiseMinutes = PromiseChoices.FirstOrDefault() is var first && first > 0 ? first : null;
    }

    [RelayCommand]
    private Task PraiseAsync() => TalkAsync(TalkKind.Praise);

    [RelayCommand]
    private Task ReassureAsync() => TalkAsync(TalkKind.Reassure);

    [RelayCommand]
    private Task DemandAsync() => TalkAsync(TalkKind.Demand);

    [RelayCommand]
    private Task PromiseAsync() => TalkAsync(TalkKind.PromiseMinutes);

    private async Task TalkAsync(TalkKind kind)
    {
        try
        {
            var row = SelectedPlayer ?? throw new DomainValidationException("Select a player first.");
            var office = Office ?? throw new DomainValidationException("Talks are not available.");
            var result = await office.TalkAsync(row.Id, kind, kind == TalkKind.PromiseMinutes ? PromiseMinutes : null);
            TalkReply = $"{result.Outcome.Reply} (morale {result.Outcome.MoraleChange:+0;-0;±0}, now {result.Morale})";
            IsTalkError = false;
            var keep = row.Id;
            await RefreshAsync();
            SelectedPlayer = Players.FirstOrDefault(p => p.Id == keep);
        }
        catch (DomainException ex)
        {
            TalkReply = ex.Message;
            IsTalkError = true;
        }
    }

    private static string Signed(double value) => value.ToString("+0.00;-0.00;0.00", CultureInfo.CurrentCulture);
}
