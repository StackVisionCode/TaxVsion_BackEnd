using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Infrastructure.Persistence.Configurations;

public sealed class MailboxHistoryEntryConfiguration : IEntityTypeConfiguration<MailboxHistoryEntry>
{
    public void Configure(EntityTypeBuilder<MailboxHistoryEntry> builder)
    {
        builder.ToTable("MailboxHistory");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.TenantId).IsRequired();
        builder.Property(e => e.Provider).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.Event).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(e => e.Reason).HasConversion<string>().HasMaxLength(30);

        builder.HasIndex(e => new { e.AccountId, e.OccurredAtUtc });
        builder.HasIndex(e => new { e.TenantId, e.OccurredAtUtc });
    }
}
