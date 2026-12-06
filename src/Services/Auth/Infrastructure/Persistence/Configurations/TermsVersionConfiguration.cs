using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

public sealed class TermsVersionConfiguration : IEntityTypeConfiguration<TermsVersion>
{
    public void Configure(EntityTypeBuilder<TermsVersion> builder)
    {
        builder.ToTable("TermsVersions");
        builder.HasKey(version => version.Id);

        builder.Property(version => version.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(version => version.Version).HasMaxLength(64).IsRequired();
        builder.Property(version => version.ContentFileId);
        builder.Property(version => version.ContentUri).HasMaxLength(2048);
        builder.Property(version => version.ContentHash).HasMaxLength(64);
        builder.Property(version => version.EffectiveFromUtc).IsRequired();
        builder.Property(version => version.Locale).HasMaxLength(16).IsRequired();
        builder.Property(version => version.CreatedAtUtc).IsRequired();
        builder.Property(version => version.CreatedByUserId).IsRequired();
        builder.Property(version => version.PublishedReason).HasMaxLength(500);
        builder.Property(version => version.RequiresReacceptance).IsRequired().HasDefaultValue(true);
        builder.Property(version => version.SourceMarkdown);

        builder.HasIndex(version => new
        {
            version.Kind,
            version.Locale,
            version.EffectiveFromUtc,
        });
    }
}

/// <summary>Borradores del Legal Center; <c>Revision</c> es el token de concurrencia.</summary>
public sealed class TermsDraftConfiguration : IEntityTypeConfiguration<TermsDraft>
{
    public void Configure(EntityTypeBuilder<TermsDraft> builder)
    {
        builder.ToTable("TermsDrafts");
        builder.HasKey(draft => draft.Id);

        builder.Property(draft => draft.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(draft => draft.Version).HasMaxLength(64).IsRequired();
        builder.Property(draft => draft.Locale).HasMaxLength(16).IsRequired();
        builder.Property(draft => draft.Markdown).IsRequired();
        builder.Property(draft => draft.Revision).IsConcurrencyToken();
        builder.Property(draft => draft.CreatedAtUtc).IsRequired();
        builder.Property(draft => draft.CreatedByUserId).IsRequired();
        builder.Property(draft => draft.UpdatedAtUtc).IsRequired();
        builder.Property(draft => draft.UpdatedByUserId).IsRequired();

        builder.HasIndex(draft => new { draft.Kind, draft.Locale });
    }
}
