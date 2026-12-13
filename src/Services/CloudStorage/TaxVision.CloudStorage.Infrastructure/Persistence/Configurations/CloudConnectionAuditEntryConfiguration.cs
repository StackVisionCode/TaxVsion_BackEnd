using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Configurations;

/// <summary>Auditoría de transiciones de External Drive: sin clave foránea, sobrevive a la conexión.</summary>
public sealed class CloudConnectionAuditEntryConfiguration : IEntityTypeConfiguration<CloudConnectionAuditEntry>
{
    public void Configure(EntityTypeBuilder<CloudConnectionAuditEntry> builder)
    {
        builder.ToTable("CloudConnectionAuditEntries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.ConnectionId).IsRequired();
        builder.Property(x => x.Provider).HasMaxLength(32).IsRequired();
        builder.Property(x => x.FromState).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.ToState).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.Reason).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Actor).HasMaxLength(CloudConnectionAuditEntry.ActorMaxLength).IsRequired();
        builder.Property(x => x.OccurredAtUtc).IsRequired();
        builder.Property(x => x.Detail).HasMaxLength(CloudConnectionAuditEntry.DetailMaxLength);
        builder.Property(x => x.MaskedAccount).HasMaxLength(CloudConnectionAuditEntry.MaskedAccountMaxLength);
        builder.HasIndex(x => new { x.TenantId, x.OccurredAtUtc });
    }
}
