using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Infrastructure.Persistence.Configurations;

/// <summary>Historial de la política del tope: qué cambió, antes y después, por qué, quién y cuándo.</summary>
public sealed class MailboxQuotaPolicyChangeConfiguration : IEntityTypeConfiguration<MailboxQuotaPolicyChange>
{
    public void Configure(EntityTypeBuilder<MailboxQuotaPolicyChange> builder)
    {
        builder.ToTable("MailboxQuotaPolicyChanges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.PolicyId).IsRequired();
        builder.Property(c => c.Setting).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Before).HasMaxLength(64).IsRequired();
        builder.Property(c => c.After).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Reason).HasMaxLength(MailboxQuotaPolicy.MaxReasonLength).IsRequired();
        builder.Property(c => c.ChangedBy).IsRequired();
        builder.Property(c => c.AtUtc).IsRequired();

        builder.HasIndex(c => c.AtUtc).HasDatabaseName("IX_MailboxQuotaPolicyChanges_AtUtc");
    }
}
