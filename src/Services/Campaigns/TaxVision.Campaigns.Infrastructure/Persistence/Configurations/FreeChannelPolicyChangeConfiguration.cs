using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Configurations;

/// <summary>Historial de la política: qué cambió, antes y después, por qué, quién y cuándo.</summary>
public sealed class FreeChannelPolicyChangeConfiguration : IEntityTypeConfiguration<FreeChannelPolicyChange>
{
    public void Configure(EntityTypeBuilder<FreeChannelPolicyChange> builder)
    {
        builder.ToTable("FreeChannelPolicyChanges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.PolicyId).IsRequired();
        builder.Property(c => c.Setting).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Before).HasMaxLength(64).IsRequired();
        builder.Property(c => c.After).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Reason).HasMaxLength(FreeChannelPolicy.MaxReasonLength).IsRequired();
        builder.Property(c => c.ChangedBy).IsRequired();
        builder.Property(c => c.AtUtc).IsRequired();

        builder.HasIndex(c => c.AtUtc).HasDatabaseName("IX_FreeChannelPolicyChanges_AtUtc");
    }
}
