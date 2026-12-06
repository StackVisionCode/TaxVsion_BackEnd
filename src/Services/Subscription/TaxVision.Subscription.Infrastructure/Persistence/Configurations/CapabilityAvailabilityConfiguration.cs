using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

/// <summary>Interruptor de capacidades de la plataforma: una fila por clave, única.</summary>
public sealed class CapabilityAvailabilityConfiguration : IEntityTypeConfiguration<CapabilityAvailability>
{
    public void Configure(EntityTypeBuilder<CapabilityAvailability> builder)
    {
        builder.ToTable("CapabilityAvailabilities");
        builder.HasKey(capability => capability.Id);
        builder.Property(capability => capability.Id).ValueGeneratedNever();
        builder.Property(capability => capability.Key).HasMaxLength(CapabilityAvailability.MaxKeyLength).IsRequired();
        builder.HasIndex(capability => capability.Key).IsUnique();
        builder.Property(capability => capability.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(capability => capability.Reason).HasMaxLength(CapabilityAvailability.MaxReasonLength);
        builder.Property(capability => capability.UpdatedAtUtc).IsRequired();
        builder.Property(capability => capability.RowVersion).IsRowVersion();
        builder.Ignore(capability => capability.IsPaused);
    }
}
