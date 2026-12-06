using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>
/// Revisiones de accesos (V2-F4-L05). Las dos tablas son de la oficina de plataforma (filtro fail-closed). Sin borrado:
/// la relación no cascadea.
/// </summary>
public sealed class PlatformAccessReviewConfiguration : IEntityTypeConfiguration<PlatformAccessReview>
{
    public void Configure(EntityTypeBuilder<PlatformAccessReview> builder)
    {
        builder.ToTable("PlatformAccessReviews");
        builder.HasKey(review => review.Id);
        builder.Ignore(review => review.DomainEvents);

        builder.Property(review => review.Reason).HasMaxLength(500).IsRequired();

        builder
            .HasMany(review => review.Decisions)
            .WithOne()
            .HasForeignKey(decision => decision.ReviewId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(review => review.Decisions).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(review => review.ReviewedAtUtc);
    }
}

public sealed class PlatformAccessReviewDecisionConfiguration : IEntityTypeConfiguration<PlatformAccessReviewDecision>
{
    public void Configure(EntityTypeBuilder<PlatformAccessReviewDecision> builder)
    {
        builder.ToTable("PlatformAccessReviewDecisions");
        builder.HasKey(decision => decision.Id);
        builder.Property(decision => decision.Id).ValueGeneratedNever();

        builder.Property(decision => decision.Decision).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(decision => decision.Note).HasMaxLength(PlatformAccessReview.MaxNoteLength);

        // Una decisión por operador y revisión; la búsqueda por operador sirve al historial de cada uno.
        builder.HasIndex(decision => new { decision.ReviewId, decision.UserId }).IsUnique();
        builder.HasIndex(decision => decision.UserId);
    }
}
