using Ebm.Domain.Careers;
using Ebm.Domain.Clubs;
using Ebm.Domain.Development;
using Ebm.Domain.Office;
using Ebm.Domain.Seasons;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ebm.Persistence.Configurations;

internal sealed class CareerConfiguration : IEntityTypeConfiguration<Career>
{
    public void Configure(EntityTypeBuilder<Career> builder)
    {
        builder.ToTable("Careers");
        builder.Property(x => x.ManagerName).HasMaxLength(Career.ManagerNameMaxLength);
        builder.HasOne<Club>().WithMany().HasForeignKey(x => x.ClubId);
        builder.HasOne<Season>().WithMany().HasForeignKey(x => x.SeasonId);

        // Manager's office (docs/OFFICE.md): defaults apply to careers stored before it.
        builder.Property(x => x.BoardConfidence).HasDefaultValue(BoardRules.StartConfidence).HasSentinel(-1);
        builder.Property(x => x.ManagerReputation).HasDefaultValue(BoardRules.StartReputation).HasSentinel(-1);
        builder.Property(x => x.AcademyLevel).HasConversion<string>().HasMaxLength(16)
            .HasDefaultValue(AcademyLevel.Standard).HasSentinel((AcademyLevel)(-1));
    }
}

/// <summary>Office records link clubs, players and fixtures by plain IDs (no foreign keys), like the news.</summary>
internal sealed class JobOfferConfiguration : IEntityTypeConfiguration<JobOffer>
{
    public void Configure(EntityTypeBuilder<JobOffer> builder)
    {
        builder.ToTable("JobOffers");
        builder.Property(x => x.Reason).HasMaxLength(JobOffer.ReasonMaxLength);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        builder.HasIndex(x => x.OfferedOn);
    }
}

internal sealed class PressAnswerConfiguration : IEntityTypeConfiguration<PressAnswer>
{
    public void Configure(EntityTypeBuilder<PressAnswer> builder)
    {
        builder.ToTable("PressAnswers");
        builder.Property(x => x.Moment).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Topic).HasConversion<string>().HasMaxLength(24);
        builder.Property(x => x.Tone).HasConversion<string>().HasMaxLength(16);
        builder.HasIndex(x => x.FixtureId);
    }
}

internal sealed class PlayerTalkConfiguration : IEntityTypeConfiguration<PlayerTalk>
{
    public void Configure(EntityTypeBuilder<PlayerTalk> builder)
    {
        builder.ToTable("PlayerTalks");
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Promise).HasConversion<string>().HasMaxLength(16);
        builder.HasIndex(x => new { x.PlayerId, x.Date });
        builder.HasIndex(x => x.DueOn);
    }
}

internal sealed class MentorshipConfiguration : IEntityTypeConfiguration<Mentorship>
{
    public void Configure(EntityTypeBuilder<Mentorship> builder)
    {
        builder.ToTable("Mentorships");
        builder.HasIndex(x => x.ClubId);
        builder.HasIndex(x => x.ProtegeId);
    }
}
