using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ebm.Desktop.ViewModels.Players;
using Ebm.Domain.Matches.Simulation;
using Ebm.Domain.Players;
using Ebm.Services.Matches;

namespace Ebm.Desktop.ViewModels.Matches;

/// <summary>A team's key player on the pre-game card (docs/MATCH_ENGINE.md §12.6).</summary>
public sealed record KeyPlayerView(string Player, string Position, int Overall, double Form, string? FaceUrl)
{
    public string FaceInitials => PlayerFaceText.Initials(Player);

    public string FormArrow => Form >= 2.5 ? "▲" : Form <= -2.5 ? "▼" : "►";

    public string FormText => PlayerForm.Describe(Form);

    public static KeyPlayerView Of(KeyPlayer key) =>
        new(key.Player.FullName, PlayerCatalog.DisplayName(key.Player.Position), key.Overall, key.Form, key.Player.FaceUrl);
}

/// <summary>The pre-game card: key matchup, the bookmakers' favourite and injury news (docs/MATCH_ENGINE.md §12.6).</summary>
public sealed partial class MatchCenterViewModel
{
    [ObservableProperty]
    private KeyPlayerView? _homeStar;

    [ObservableProperty]
    private KeyPlayerView? _awayStar;

    [ObservableProperty]
    private string _favourite = string.Empty;

    [ObservableProperty]
    private string _homeNews = string.Empty;

    [ObservableProperty]
    private string _awayNews = string.Empty;

    [ObservableProperty]
    private bool _showPreviewCard;

    /// <summary>What the game means (docs/MATCH_ENGINE.md §12.9).</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _stakes = [];

    private void FillPreviewCard(MatchPreview preview)
    {
        if (preview.Outlook is not { } outlook)
        {
            ClearPreviewCard();
            return;
        }

        HomeStar = outlook.HomeStar is { } h ? KeyPlayerView.Of(h) : null;
        AwayStar = outlook.AwayStar is { } a ? KeyPlayerView.Of(a) : null;
        var homeFavourite = outlook.HomeWinChance >= 0.5;
        var chance = homeFavourite ? outlook.HomeWinChance : 1 - outlook.HomeWinChance;
        Favourite = string.Create(
            CultureInfo.CurrentCulture,
            $"{(homeFavourite ? preview.Home.Name : preview.Away.Name)} favourites · {chance:P0} · odds {outlook.HomeOdds:0.00} – {outlook.AwayOdds:0.00}");
        HomeNews = News(preview.HomeNews);
        AwayNews = News(preview.AwayNews);
        Stakes = [.. preview.Stakes.Select(s => s.Headline)];
        ShowPreviewCard = true;
    }

    private void ClearPreviewCard()
    {
        ShowPreviewCard = false;
        HomeStar = AwayStar = null;
        Favourite = HomeNews = AwayNews = string.Empty;
        Stakes = [];
    }

    private static string News(IReadOnlyList<string> lines) => lines.Count == 0 ? "No injury news." : string.Join(Environment.NewLine, lines);
}
