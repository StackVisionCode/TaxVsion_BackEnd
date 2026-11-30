using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Infrastructure.Persistence.Configurations;

/// <summary>Historial del interruptor: qué cambió, antes y después, por qué, quién y cuándo.</summary>
public sealed class PlatformApplicationAccessPolicyChangeConfiguration
    : IEntityTypeConfiguration<PlatformApplicationAccessPolicyChange>
{
    public void Configure(EntityTypeBuilder<PlatformApplicationAccessPolicyChange> builder)
    {
        builder.ToTable("PlatformApplicationAccessPolicyChanges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.PolicyId).IsRequired();
        builder.Property(c => c.Setting).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Before).HasMaxLength(64).IsRequired();
        builder.Property(c => c.After).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Reason).HasMaxLength(PlatformApplicationAccessPolicy.MaxReasonLength).IsRequired();
        builder.Property(c => c.ChangedBy).IsRequired();
        builder.Property(c => c.AtUtc).IsRequired();

        builder.HasIndex(c => c.AtUtc).HasDatabaseName("IX_PlatformApplicationAccessPolicyChanges_AtUtc");
    }
}
