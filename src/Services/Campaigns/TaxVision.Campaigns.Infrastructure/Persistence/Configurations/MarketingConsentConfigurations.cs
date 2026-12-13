using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Campaigns.Domain.Consent;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Configurations;

/// <summary>CA-04: pruebas de consentimiento por canal y destino (solo se agregan).</summary>
public sealed class MarketingConsentConfiguration : IEntityTypeConfiguration<MarketingConsent>
{
    public void Configure(EntityTypeBuilder<MarketingConsent> builder)
    {
        builder.ToTable("MarketingConsents");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.TenantId).IsRequired();
        builder.Property(c => c.Channel).HasConversion<int>().IsRequired();
        builder.Property(c => c.Destination).HasMaxLength(MarketingConsent.MaxDestinationLength).IsRequired();
        builder.Property(c => c.ContactId);
        builder.Property(c => c.Source).HasConversion<int>().IsRequired();
        builder.Property(c => c.DisclosureText).HasMaxLength(MarketingConsent.MaxDisclosureLength).IsRequired();
        builder.Property(c => c.Evidence).HasMaxLength(MarketingConsent.MaxEvidenceLength);
        builder.Property(c => c.CapturedByUserId).IsRequired();
        builder.Property(c => c.CapturedAtUtc).IsRequired();
        builder.Property(c => c.TenantPurgedAtUtc);

        builder
            .HasIndex(c => new
            {
                c.TenantId,
                c.Channel,
                c.Destination,
            })
            .HasDatabaseName("IX_MarketingConsents_TenantId_Channel_Destination");
        builder
            .HasIndex(c => new { c.TenantId, c.ContactId })
            .HasFilter("[ContactId] IS NOT NULL")
            .HasDatabaseName("IX_MarketingConsents_TenantId_ContactId");
        // D-79: el job de retención busca las pruebas de oficinas purgadas.
        builder
            .HasIndex(c => c.TenantPurgedAtUtc)
            .HasFilter("[TenantPurgedAtUtc] IS NOT NULL")
            .HasDatabaseName("IX_MarketingConsents_TenantPurgedAtUtc");
    }
}

/// <summary>Política de consentimiento de la plataforma: una fila sin oficina y su historial de cambios.</summary>
public sealed class MarketingConsentPolicyConfiguration : IEntityTypeConfiguration<MarketingConsentPolicy>
{
    public void Configure(EntityTypeBuilder<MarketingConsentPolicy> builder)
    {
        builder.Ignore(p => p.DomainEvents);
        builder.Ignore(p => p.Rules);

        builder.ToTable("MarketingConsentPolicies");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.SmsProofRequired).IsRequired();
        builder.Property(p => p.SmsWindowOpens).IsRequired();
        builder.Property(p => p.SmsWindowCloses).IsRequired();
        builder.Property(p => p.FallbackWindowOpens).IsRequired();
        builder.Property(p => p.FallbackWindowCloses).IsRequired();
        builder.Property(p => p.PurgedProofRetentionYears).IsRequired();
        builder.Property(p => p.UpdatedAtUtc).IsRequired();
        builder.Property(p => p.UpdatedBy).IsRequired();
        builder.Property(p => p.Version).IsRowVersion();

        builder.HasMany(p => p.Changes).WithOne().HasForeignKey(c => c.PolicyId).OnDelete(DeleteBehavior.Cascade);
        builder
            .Metadata.FindNavigation(nameof(MarketingConsentPolicy.Changes))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>Historial de la política: qué cambió, antes y después, por qué, quién y cuándo.</summary>
public sealed class MarketingConsentPolicyChangeConfiguration : IEntityTypeConfiguration<MarketingConsentPolicyChange>
{
    public void Configure(EntityTypeBuilder<MarketingConsentPolicyChange> builder)
    {
        builder.ToTable("MarketingConsentPolicyChanges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.PolicyId).IsRequired();
        builder.Property(c => c.Setting).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Before).HasMaxLength(64).IsRequired();
        builder.Property(c => c.After).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Reason).HasMaxLength(MarketingConsentPolicy.MaxReasonLength).IsRequired();
        builder.Property(c => c.ChangedBy).IsRequired();
        builder.Property(c => c.AtUtc).IsRequired();

        builder.HasIndex(c => c.AtUtc).HasDatabaseName("IX_MarketingConsentPolicyChanges_AtUtc");
    }
}
