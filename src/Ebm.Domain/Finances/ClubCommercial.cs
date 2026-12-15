using Ebm.Domain.Clubs;
using Ebm.Domain.Common;

namespace Ebm.Domain.Finances;

/// <summary>The club's ticket prices against the standard price for its reputation (docs/FINANCES.md §8).</summary>
public enum TicketPricing
{
    VeryLow,
    Low,
    Normal,
    High,
    VeryHigh,
}

/// <summary>What a club can invest in to earn more (docs/FINANCES.md §8).</summary>
public enum CommercialProject
{
    /// <summary>Club shop, online store and licensing: monthly merchandise income.</summary>
    Merchandise,

    /// <summary>VIP boxes and corporate seats: income at every home game.</summary>
    Hospitality,

    /// <summary>More seats in the home arena.</summary>
    ArenaExpansion,
}

public readonly record struct ClubCommercialId(Guid Value) : IEntityId<ClubCommercialId>
{
    public static ClubCommercialId New() => new(Guid.CreateVersion7());

    public static ClubCommercialId From(Guid value) => new(value);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// A club's commercial decisions (docs/FINANCES.md §8): ticket pricing, merchandise and hospitality levels, arena
/// expansions and the arena naming-rights deal. One row per club, created when the user first changes something; a
/// club without one runs on the defaults (normal prices, nothing built).
/// </summary>
public sealed class ClubCommercial : Entity<ClubCommercialId>
{
    public ClubCommercial(ClubCommercialId id, ClubId clubId)
        : base(id)
    {
        ClubId = Guard.Required(clubId, nameof(clubId));
        TicketPricing = TicketPricing.Normal;
    }

    private ClubCommercial()
    {
    }

    public ClubId ClubId { get; private set; }

    public TicketPricing TicketPricing { get; private set; }

    public int MerchandiseLevel { get; private set; }

    public int HospitalityLevel { get; private set; }

    /// <summary>Arena expansions built so far (each costs more than the last).</summary>
    public int ArenaExpansions { get; private set; }

    /// <summary>The last day of the arena naming-rights deal; <c>null</c> when none was ever signed.</summary>
    public DateOnly? NamingRightsUntil { get; private set; }

    /// <summary>Monthly income of the naming-rights deal, fixed when it is signed.</summary>
    public long NamingRightsMonthly { get; private set; }

    public int Level(CommercialProject project) => project switch
    {
        CommercialProject.Merchandise => MerchandiseLevel,
        CommercialProject.Hospitality => HospitalityLevel,
        CommercialProject.ArenaExpansion => ArenaExpansions,
        _ => throw new DomainValidationException("Unknown project."),
    };

    public bool HasNamingRights(DateOnly date) => NamingRightsUntil is { } until && date <= until;

    public void SetTicketPricing(TicketPricing pricing) => TicketPricing = Guard.Defined(pricing, "Ticket pricing");

    public void Upgrade(CommercialProject project)
    {
        if (Level(project) >= CommercialRules.MaxLevel(project))
        {
            throw new DomainValidationException("This project is already at its highest level.");
        }

        _ = project switch
        {
            CommercialProject.Merchandise => ++MerchandiseLevel,
            CommercialProject.Hospitality => ++HospitalityLevel,
            _ => ++ArenaExpansions,
        };
    }

    public void SignNamingRights(DateOnly until, long monthly)
    {
        if (monthly <= 0)
        {
            throw new DomainValidationException("A naming-rights deal needs an income.");
        }

        NamingRightsUntil = until;
        NamingRightsMonthly = monthly;
    }
}

/// <summary>
/// Prices, costs and returns of the club's commercial decisions (docs/FINANCES.md §8). Pure; amounts in whole euros.
/// Investment costs scale with reputation (<see cref="Scale"/>): a big club's shop costs more and earns more.
/// </summary>
public static class CommercialRules
{
    /// <summary>Ticket price multiplier, demand multiplier and reputation change per season of each pricing.</summary>
    public static (double Price, double Demand, int ReputationPerSeason) Pricing(TicketPricing pricing) => pricing switch
    {
        TicketPricing.VeryLow => (0.70, 1.25, 2),
        TicketPricing.Low => (0.85, 1.12, 1),
        TicketPricing.High => (1.20, 0.88, -1),
        TicketPricing.VeryHigh => (1.40, 0.76, -2),
        _ => (1.0, 1.0, 0),
    };

    public static int MaxLevel(CommercialProject project) => 3;

    /// <summary>Cost factor of an investment: 0.5 at reputation 0, 1.0 at 50, 1.5 at 100.</summary>
    public static double Scale(int reputation) => 0.5 + (reputation / 100.0);

    /// <summary>What building <paramref name="project"/>'s next level (1-based <paramref name="nextLevel"/>) costs.</summary>
    public static long UpgradeCost(CommercialProject project, int nextLevel, int reputation, int capacity)
    {
        long[] steps = project switch
        {
            CommercialProject.Merchandise => [120_000, 250_000, 450_000],
            CommercialProject.Hospitality => [90_000, 180_000, 320_000],
            _ => [],
        };
        if (project == CommercialProject.ArenaExpansion)
        {
            return (long)Math.Round(ExpansionSeats(capacity) * SeatCost * nextLevel * Scale(reputation));
        }

        return (long)Math.Round(steps[Math.Clamp(nextLevel, 1, steps.Length) - 1] * Scale(reputation));
    }

    /// <summary>Euros per new seat of the first expansion (each further one costs this many times more).</summary>
    public const long SeatCost = 600;

    /// <summary>Seats an expansion adds: a tenth of the arena, at least 500.</summary>
    public static int ExpansionSeats(int capacity) => Math.Max(500, (int)Math.Round(capacity * 0.10 / 100.0) * 100);

    /// <summary>Monthly merchandise income at a level (0 = no commercial department).</summary>
    public static long MerchandiseMonthly(int level, int reputation)
    {
        double[] factor = [0, 1.0, 2.2, 3.6];
        return (long)Math.Round(factor[Math.Clamp(level, 0, 3)] * (1_000 + (80 * reputation)));
    }

    /// <summary>Hospitality income of one home game at a level (big games pay more).</summary>
    public static long HospitalityPerGame(int level, int reputation, bool bigGame = false) =>
        (long)Math.Round(Math.Clamp(level, 0, 3) * (400 + (30 * reputation)) * (bigGame ? 1.5 : 1.0));

    /// <summary>Length of an arena naming-rights deal.</summary>
    public const int NamingRightsYears = 3;

    /// <summary>Reputation the club loses when it sells its arena's name (fans dislike it).</summary>
    public const int NamingRightsReputationCost = 3;

    public static long NamingRightsMonthly(int reputation) => 400L * reputation;
}
