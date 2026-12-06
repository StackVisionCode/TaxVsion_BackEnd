using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>Mapeo de la auditoría de operadores: índice único por evento y disparador de solo escritura.</summary>
public sealed class PlatformAuditEntryConfiguration : IEntityTypeConfiguration<PlatformAuditEntry>
{
    public const string AppendOnlyTrigger = "TR_PlatformAuditEntries_AppendOnly";

    public void Configure(EntityTypeBuilder<PlatformAuditEntry> builder)
    {
        // Con disparador, EF no usa OUTPUT al insertar.
        builder.ToTable("PlatformAuditEntries", table => table.HasTrigger(AppendOnlyTrigger));
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Action).HasMaxLength(PlatformAuditEntry.ActionMaxLength).IsRequired();
        builder
            .Property(entry => entry.ResourceType)
            .HasMaxLength(PlatformAuditEntry.ResourceTypeMaxLength)
            .IsRequired();
        builder.Property(entry => entry.ResourceId).HasMaxLength(PlatformAuditEntry.ResourceIdMaxLength).IsRequired();
        builder.Property(entry => entry.Outcome).HasMaxLength(PlatformAuditEntry.OutcomeMaxLength).IsRequired();
        builder.Property(entry => entry.Reason).HasMaxLength(PlatformAuditEntry.ReasonMaxLength);
        builder.Property(entry => entry.TicketId).HasMaxLength(PlatformAuditEntry.TicketIdMaxLength);
        builder.Property(entry => entry.IpMasked).HasMaxLength(PlatformAuditEntry.IpMaskedMaxLength);
        builder
            .Property(entry => entry.SourceService)
            .HasMaxLength(PlatformAuditEntry.SourceServiceMaxLength)
            .IsRequired();
        builder.Property(entry => entry.CorrelationId).HasMaxLength(PlatformAuditEntry.CorrelationIdMaxLength);

        builder.HasIndex(entry => entry.EventId).IsUnique();
        builder.HasIndex(entry => entry.OccurredAtUtc);
        builder.HasIndex(entry => new { entry.OperatorUserId, entry.OccurredAtUtc });
        builder.HasIndex(entry => new { entry.TargetTenantId, entry.OccurredAtUtc });
        builder.HasIndex(entry => new { entry.Action, entry.OccurredAtUtc });
    }
}
