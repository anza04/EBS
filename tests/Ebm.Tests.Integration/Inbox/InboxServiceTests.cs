using Ebm.Domain.Clubs;
using Ebm.Domain.Contracts;
using Ebm.Domain.Medical;
using Ebm.Domain.Players;
using Ebm.Services.Inbox;
using Ebm.Tests.Integration.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Ebm.Tests.Integration.Inbox;

/// <summary>The manager's inbox (docs/INBOX.md).</summary>
public sealed class InboxServiceTests : IAsyncLifetime
{
    private static readonly DateOnly Today = new(2026, 11, 16);

    private readonly TestClock _clock = new(Today);
    private TestDatabase _db = null!;
    private SampleWorld _world = null!;

    private IInboxService Inbox => _db.Services.GetRequiredService<IInboxService>();

    public async Task InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync(_clock);
        _world = await SampleWorld.SeedAsync(_db);
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    [Fact]
    public async Task A_new_injury_and_an_expiring_contract_need_a_decision()
    {
        var injury = new Injury(InjuryId.New(), _world.Player.Id, _world.HomeClub.Id, InjuryType.HamstringStrain, InjurySource.Match, Today.AddDays(-1), 20, false);
        injury.Assess(Today.AddDays(-1), Today.AddDays(19));
        var expiring = new Player(PlayerId.New(), "Ending", "Soon", Today.AddYears(-30), _world.Italy.Id, 198, 95, Position.PowerForward, PlayerAttributes.Uniform(55));
        await _db.WriteAsync(s =>
        {
            s.Repo<Injury, InjuryId>().Add(injury);
            s.Repo<Player, PlayerId>().Add(expiring);
            s.Repo<Contract, ContractId>().Add(Contract.ForPlayer(ContractId.New(), _world.HomeClub.Id, expiring.Id, SampleWorld.SeasonStart, Today.AddDays(20), 90_000));
        });

        var items = await Inbox.GetAsync(_world.HomeClub.Id);

        var hurt = Assert.Single(items, i => i.Kind == InboxKind.Injury);
        Assert.Equal((InboxPriority.High, _world.Player.Id), (hurt.Priority, hurt.PlayerId!.Value));
        Assert.Contains(InboxAction.AutoLineup, hurt.Actions);
        var contract = Assert.Single(items, i => i.Kind == InboxKind.ExpiringContract);
        Assert.Equal((InboxPriority.Normal, expiring.Id), (contract.Priority, contract.PlayerId!.Value));
        Assert.Contains(items, i => i.Kind == InboxKind.ShortOfPlayers);
        Assert.Equal(items.OrderBy(i => i.Priority).Select(i => i.Key), items.Select(i => i.Key));
    }

    [Fact]
    public async Task Old_injuries_and_distant_contracts_stay_out()
    {
        var injury = new Injury(InjuryId.New(), _world.Player.Id, _world.HomeClub.Id, InjuryType.HamstringStrain, InjurySource.Match, Today.AddDays(-30), 60, false);
        injury.Assess(Today.AddDays(-30), Today.AddDays(30));
        await _db.WriteAsync(s => s.Repo<Injury, InjuryId>().Add(injury));

        var items = await Inbox.GetAsync(_world.HomeClub.Id);

        Assert.DoesNotContain(items, i => i.Kind is InboxKind.Injury or InboxKind.ExpiringContract);
    }

    [Fact]
    public async Task An_unknown_club_has_an_empty_inbox() => Assert.Empty(await Inbox.GetAsync(ClubId.New()));
}
