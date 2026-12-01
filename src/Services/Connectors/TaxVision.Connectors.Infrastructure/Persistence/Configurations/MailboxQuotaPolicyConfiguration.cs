using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Infrastructure.Persistence.Configurations;

/// <summary>Interruptor del tope de buzones: una fila sin oficina y su historial de cambios.</summary>
public sealed class MailboxQuotaPolicyConfiguration : IEntityTypeConfiguration<MailboxQuotaPolicy>
{
    public void Configure(EntityTypeBuilder<MailboxQuotaPolicy> builder)
    {
        builder.Ignore(p => p.DomainEvents);

        builder.ToTable("MailboxQuotaPolicies");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Mode).HasConversion<int>().IsRequired();
        builder
            .Property(p => p.AutomatedDailyCap)
            .HasDefaultValue(MailboxQuotaPolicy.DefaultAutomatedDailyCap)
            .IsRequired();
        builder.Property(p => p.UpdatedAtUtc).IsRequired();
        builder.Property(p => p.UpdatedBy).IsRequired();
        builder.Property(p => p.Version).IsRowVersion();

        builder.HasMany(p => p.Changes).WithOne().HasForeignKey(c => c.PolicyId).OnDelete(DeleteBehavior.Cascade);
        builder
            .Metadata.FindNavigation(nameof(MailboxQuotaPolicy.Changes))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}
