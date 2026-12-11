using Ebm.Domain.Clubs;
using Ebm.Domain.Common;
using Ebm.Domain.Contracts;
using Ebm.Domain.Countries;
using Ebm.Domain.Players;
using Ebm.Domain.Staff;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ebm.Persistence.Configurations;

internal sealed class PlayerConfiguration : IEntityTypeConfiguration<Player>
{
    public void Configure(EntityTypeBuilder<Player> builder)
    {
        builder.ToTable("Players", t =>
        {
            t.HasCheckConstraint("CK_Players_Height", $"HeightCm BETWEEN {Player.MinHeightCm} AND {Player.MaxHeightCm}");
            t.HasCheckConstraint("CK_Players_Weight", $"WeightKg BETWEEN {Player.MinWeightKg} AND {Player.MaxWeightKg}");
        });
        builder.Property(x => x.FirstName).HasMaxLength(Player.NameMaxLength).IsRequired();
        builder.Property(x => x.LastName).HasMaxLength(Player.NameMaxLength).IsRequired();
        builder.Property(x => x.Position).HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.SecondaryPositions)
            .HasConversion(v => v.ToString(), v => PositionSet.Parse(v))
            .HasMaxLength(100)
            .HasDefaultValue(PositionSet.Empty);
        builder.Property(x => x.InjuryStatus).HasConversion<string>().HasMaxLength(16).HasDefaultValue(InjuryStatus.Healthy);

        // Columns added in Step 05 have defaults so existing rows upgrade in place; their ranges are checked by the
        // domain only (a check constraint would force SQLite to rebuild the Players table, decision 21).
        builder.Property(x => x.WingspanCm).HasDefaultValue(0);
        builder.Property(x => x.Experience).HasDefaultValue(Player.DefaultExperience);
        builder.Property(x => x.Reputation).HasDefaultValue(Player.DefaultReputation);
        builder.Property(x => x.Potential).HasDefaultValue(Player.DefaultPotential);
        builder.Property(x => x.Fitness).HasDefaultValue(Player.DefaultFitness);
        builder.Property(x => x.Morale).HasDefaultValue(Player.DefaultMorale);
        builder.HasOne<Country>().WithMany().HasForeignKey(x => x.NationalityId);
        builder.HasOne<Country>().WithMany().HasForeignKey(x => x.SecondNationalityId);
        builder.Ignore(x => x.Nationalities);
        builder.Ignore(x => x.IsRetired);
        builder.Property(x => x.ProfileStatus).HasConversion<string>().HasMaxLength(16).HasDefaultValue(DataStatus.Unverified);
        builder.Property(x => x.AttributesStatus).HasConversion<string>().HasMaxLength(16).HasDefaultValue(DataStatus.Unverified);
        builder.Property(x => x.Source).HasMaxLength(DataQuality.SourceMaxLength);
        builder.Property(x => x.FaceUrl).HasMaxLength(Player.FaceUrlMaxLength);
        builder.HasIndex(x => new { x.LastName, x.FirstName });

        // Attributes and tendencies live in their own tables (1:1, keyed by PlayerId) and always load with the player.
        builder.OwnsOne(x => x.Attributes, attributes =>
        {
            attributes.ToTable("PlayerAttributes", t => t.HasCheckConstraint("CK_PlayerAttributes_Range", RangeCheck(PlayerCatalog.Attributes)));
            attributes.WithOwner().HasForeignKey("PlayerId");
            attributes.HasKey("PlayerId");
        });
        builder.Navigation(x => x.Attributes).IsRequired();
        builder.OwnsOne(x => x.Tendencies, tendencies =>
        {
            tendencies.ToTable("PlayerTendencies", t => t.HasCheckConstraint("CK_PlayerTendencies_Range", RangeCheck(PlayerCatalog.Tendencies)));
            tendencies.WithOwner().HasForeignKey("PlayerId");
            tendencies.HasKey("PlayerId");
        });
        builder.Navigation(x => x.Tendencies).IsRequired();
    }

    private static string RangeCheck<TKey>(IEnumerable<TKey> columns)
        where TKey : struct, Enum =>
        string.Join(" AND ", columns.Select(c => $"{c} BETWEEN {RatingSet<TKey>.MinRating} AND {RatingSet<TKey>.MaxRating}"));
}

internal sealed class PlayerClubHistoryEntryConfiguration : IEntityTypeConfiguration<PlayerClubHistoryEntry>
{
    public void Configure(EntityTypeBuilder<PlayerClubHistoryEntry> builder)
    {
        builder.ToTable("PlayerClubHistory", t => t.HasCheckConstraint("CK_PlayerClubHistory_Dates", "EndDate IS NULL OR EndDate >= StartDate"));
        builder.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId);
        builder.HasOne<Club>().WithMany().HasForeignKey(x => x.ClubId);
        builder.HasIndex(x => new { x.PlayerId, x.StartDate });
        builder.HasIndex(x => x.ClubId);

        // At most one current (open) club spell per player.
        builder.HasIndex(x => x.PlayerId).IsUnique().HasFilter("EndDate IS NULL").HasDatabaseName("IX_PlayerClubHistory_PlayerId_Current");
    }
}

internal sealed class StaffMemberConfiguration : IEntityTypeConfiguration<StaffMember>
{
    public void Configure(EntityTypeBuilder<StaffMember> builder)
    {
        builder.ToTable("Staff");
        builder.Property(x => x.FirstName).HasMaxLength(StaffMember.NameMaxLength).IsRequired();
        builder.Property(x => x.LastName).HasMaxLength(StaffMember.NameMaxLength).IsRequired();
        builder.Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
        // Step 28 attributes replace the Step 20 Ability column (now derived from the role, docs/STAFF.md §3).
        builder.Property(x => x.TacticalKnowledge).HasDefaultValue(StaffMember.DefaultAbility);
        builder.Property(x => x.Development).HasDefaultValue(StaffMember.DefaultAbility);
        builder.Property(x => x.Motivation).HasDefaultValue(StaffMember.DefaultAbility);
        builder.Property(x => x.Scouting).HasDefaultValue(StaffMember.DefaultAbility);
        builder.Property(x => x.MedicalExpertise).HasDefaultValue(StaffMember.DefaultAbility);
        builder.Property(x => x.Reputation).HasDefaultValue(StaffMember.DefaultAbility);
        builder.Property(x => x.Experience).HasDefaultValue(0);
        builder.Property(x => x.Style).HasConversion<string>().HasMaxLength(32).HasDefaultValue(CoachingStyle.Balanced);
        builder.Property(x => x.PreferredOffense).HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.PreferredDefense).HasConversion<string>().HasMaxLength(32);
        builder.Ignore(x => x.Ability);
        builder.Ignore(x => x.Profile);
        builder.Ignore(x => x.FullName);
        builder.HasOne<Country>().WithMany().HasForeignKey(x => x.NationalityId);
    }
}

internal sealed class ContractConfiguration : IEntityTypeConfiguration<Contract>
{
    public void Configure(EntityTypeBuilder<Contract> builder)
    {
        builder.ToTable("Contracts", t =>
        {
            t.HasCheckConstraint("CK_Contracts_OnePerson", "(PlayerId IS NULL) <> (StaffMemberId IS NULL)");
            t.HasCheckConstraint("CK_Contracts_Dates", "EndDate > StartDate");
            t.HasCheckConstraint("CK_Contracts_Salary", "AnnualSalary >= 0");
        });
        builder.HasOne<Club>().WithMany().HasForeignKey(x => x.ClubId);
        builder.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId);
        builder.HasOne<StaffMember>().WithMany().HasForeignKey(x => x.StaffMemberId);

        // Columns added in Step 07 have defaults so existing contracts upgrade in place; their rules are checked by the
        // domain only (a check constraint would force SQLite to rebuild the Contracts table, decision 21).
        // Both enum defaults are the enums' value 0, so no sentinel is needed (decision 26).
        builder.Property(x => x.PaymentFrequency).HasConversion<string>().HasMaxLength(16).HasDefaultValue(PaymentFrequency.Monthly);
        builder.Property(x => x.SigningBonus).HasDefaultValue(0L);
        builder.Property(x => x.PerformanceBonuses)
            .HasConversion(v => v.ToString(), v => PerformanceBonuses.Parse(v))
            .HasMaxLength(200)
            .HasDefaultValue(PerformanceBonuses.None);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).HasDefaultValue(ContractStatus.Active);
        builder.Property(x => x.TermsStatus).HasConversion<string>().HasMaxLength(16).HasDefaultValue(DataStatus.Unverified);
        builder.Property(x => x.Source).HasMaxLength(DataQuality.SourceMaxLength);
        builder.Property(x => x.TerminationCompensation).HasDefaultValue(0L);

        // Step 25 promises: nullable or defaulted, so existing contracts upgrade in place.
        builder.Property(x => x.PromisedRole).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.PromiseStatus).HasConversion<string>().HasMaxLength(16).HasDefaultValue(PromiseStatus.None);
        builder.Ignore(x => x.Promises);
        builder.HasIndex(x => new { x.ClubId, x.EndDate });
    }
}
