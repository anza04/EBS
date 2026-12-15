using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Players;

namespace Ebm.Domain.Development;

/// <summary>What a club spends on its youth academy (docs/OFFICE.md §6).</summary>
public enum AcademyLevel
{
    Basic,
    Standard,
    Elite,
}

public readonly record struct MentorshipId(Guid Value) : IEntityId<MentorshipId>
{
    public static MentorshipId New() => new(Guid.CreateVersion7());

    public static MentorshipId From(Guid value) => new(value);

    public override string ToString() => Value.ToString();
}

/// <summary>A veteran mentoring a young player at the same club (docs/OFFICE.md §6.2). Ended, never deleted.</summary>
public sealed class Mentorship : Entity<MentorshipId>
{
    public Mentorship(MentorshipId id, ClubId clubId, PlayerId protegeId, PlayerId mentorId, DateOnly startDate)
        : base(id)
    {
        ClubId = Guard.Required(clubId, nameof(clubId));
        ProtegeId = Guard.Required(protegeId, nameof(protegeId));
        MentorId = Guard.Required(mentorId, nameof(mentorId));
        if (protegeId == mentorId)
        {
            throw new DomainValidationException("A player cannot mentor himself.");
        }

        StartDate = startDate;
    }

    private Mentorship()
    {
    }

    public ClubId ClubId { get; private set; }

    public PlayerId ProtegeId { get; private set; }

    public PlayerId MentorId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly? EndDate { get; private set; }

    public bool IsActive => EndDate is null;

    public void End(DateOnly date) => EndDate ??= date < StartDate ? StartDate : date;
}

/// <summary>A youth player's showing at the youth cup.</summary>
public sealed record YouthCupStandout(PlayerId PlayerId, string Name, int Score);

/// <summary>Where the academy finished at the youth cup and who stood out.</summary>
public sealed record YouthCupResult(int Place, int Teams, IReadOnlyList<YouthCupStandout> Standouts)
{
    public string Finish => Place switch
    {
        1 => "won the youth cup",
        2 => "lost the youth cup final",
        <= 4 => "reached the youth cup semi-finals",
        _ => "went out in the youth cup group stage",
    };
}

/// <summary>Youth academy rules: costs, intake, growth, mentors and the youth cup (docs/OFFICE.md §6). Pure.</summary>
public static class AcademyRules
{
    /// <summary>Mentors must be at least this old; protégés at most <see cref="MaxProtegeAge"/>.</summary>
    public const int MinMentorAge = 27;

    public const int MaxProtegeAge = 22;

    /// <summary>Young first-team players up to this age can be sent down to the youth squad.</summary>
    public const int MaxYouthAge = 21;

    /// <summary>The youth cup is played on this day of the year (month, day).</summary>
    public const int CupMonth = 4;

    public const int CupDay = 15;

    public const int CupTeams = 8;

    /// <summary>Academy cost per month, in euros, scaled by the club's reputation (a big club's academy costs more).</summary>
    public static long MonthlyCost(AcademyLevel level, int reputation) => level switch
    {
        AcademyLevel.Basic => 0,
        AcademyLevel.Standard => 4_000L * Math.Max(1, reputation) / 10,
        _ => 15_000L * Math.Max(1, reputation) / 10,
    };

    /// <summary>Extra youth players a year: basic none of the second, elite one more.</summary>
    public static int IntakeSize(AcademyLevel level, int baseSize) => level switch
    {
        AcademyLevel.Basic => 1,
        AcademyLevel.Standard => baseSize,
        _ => baseSize + 1,
    };

    /// <summary>Potential points added to (or taken from) every youth intake player.</summary>
    public static int PotentialBonus(AcademyLevel level) => level switch
    {
        AcademyLevel.Basic => -4,
        AcademyLevel.Standard => 0,
        _ => 6,
    };

    /// <summary>Weekly growth factor of the club's youth-squad players.</summary>
    public static double YouthGrowth(AcademyLevel level) => level switch
    {
        AcademyLevel.Basic => 0.9,
        AcademyLevel.Standard => 1.0,
        _ => 1.15,
    };

    /// <summary>Weekly growth factor of a mentored player: 1.04 to 1.2 from the mentor's leadership and work rate.</summary>
    public static double MentorGrowth(int leadership, int workRate) => 1.04 + (0.16 * ((leadership + workRate) / 2.0) / 100.0);

    public static bool CanMentor(int mentorAge, int protegeAge) => mentorAge >= MinMentorAge && protegeAge <= MaxProtegeAge;

    /// <summary>
    /// The youth cup: the academy's strength is the mean overall of its best five youth players (missing places count
    /// 30) plus the academy level; the eight academies of the field are ranked with a random draw of ±6.
    /// </summary>
    public static int Strength(IEnumerable<int> youthOveralls, AcademyLevel level)
    {
        var best = youthOveralls.OrderDescending().Concat(Enumerable.Repeat(30, 5)).Take(5).ToList();
        return (int)Math.Round(best.Average()) + ((int)level * 3);
    }

    /// <summary>The academy's place among the field (strengths of the other academies), from a seeded draw.</summary>
    public static int Place(int strength, IReadOnlyList<int> field, Random random)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(random);
        var own = strength + random.Next(-6, 7);
        return 1 + field.Count(f => f + random.Next(-6, 7) > own);
    }

    /// <summary>Attribute points a standout earns from the tournament: 3 for the cup winner's best, 2 otherwise.</summary>
    public static int StandoutGain(int place) => place == 1 ? 3 : 2;
}
