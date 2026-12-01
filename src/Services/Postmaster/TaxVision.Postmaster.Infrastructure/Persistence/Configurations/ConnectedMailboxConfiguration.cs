using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Postmaster.Domain.Projections;

namespace TaxVision.Postmaster.Infrastructure.Persistence.Configurations;

internal sealed class ConnectedMailboxConfiguration : IEntityTypeConfiguration<ConnectedMailbox>
{
    public void Configure(EntityTypeBuilder<ConnectedMailbox> builder)
    {
        builder.ToTable("ConnectedMailboxes");

        builder.HasKey(a => a.Id);
        // Id es Guid client-generado (Guid.NewGuid() en ForNewConnection) — ver SystemEmailProviderConfiguration.
        // Especialmente relevante acá: se crea al conectar y se actualiza al desconectar (consumers de
        // connectors.tenant_email_account.*), el patrón exacto de doble-touch que dispara el bug.
        builder.Property(a => a.Id).ValueGeneratedNever();

        builder.Property(a => a.TenantId).IsRequired();
        builder.Property(a => a.AccountId).IsRequired();
        builder.Property(a => a.ProviderCode).IsRequired().HasMaxLength(50);
        builder.Property(a => a.FromAddress).IsRequired().HasMaxLength(320);
        builder.Property(a => a.IsActive).IsRequired();
        builder.Property(a => a.ConnectedAtUtc).IsRequired();
        builder.Property(a => a.DisconnectedAtUtc);
        builder.Property(a => a.UpdatedAtUtc).IsRequired();
        builder.Property(a => a.OwnerUserId);
        // Filas anteriores: dueño desconocido hasta que MailboxOwnershipBackfill lo lea de Connectors.
        builder.Property(a => a.OwnershipKnown).IsRequired();
        builder.Property(a => a.IsDefaultSender).HasDefaultValue(false).IsRequired();
        builder.Ignore(a => a.IsOfficeMailbox);

        builder.HasIndex(a => new { a.TenantId, a.AccountId }).IsUnique();
        builder.HasIndex(a => new
        {
            a.TenantId,
            a.IsActive,
            a.ConnectedAtUtc,
        });
    }
}
