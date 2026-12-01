using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Quotas;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

/// <summary>Modo de cada cupo vendible: una fila por clave, sin oficina.</summary>
public sealed class QuotaEnforcementModeProjectionConfiguration
    : IEntityTypeConfiguration<QuotaEnforcementModeProjection>
{
    public void Configure(EntityTypeBuilder<QuotaEnforcementModeProjection> builder)
    {
        builder.ToTable("QuotaEnforcementModes");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Key).HasMaxLength(QuotaEnforcementModeProjection.KeyMaxLength).IsRequired();
        builder.HasIndex(p => p.Key).IsUnique();
        builder.Property(p => p.OwnerContext).HasMaxLength(QuotaEnforcementModeProjection.OwnerMaxLength).IsRequired();
        builder.Property(p => p.Mode).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(p => p.ChangedAtUtc).IsRequired();
        builder.Property(p => p.ReceivedAtUtc).IsRequired();
    }
}
