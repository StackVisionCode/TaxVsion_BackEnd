using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Configurations;

/// <summary>Auditoría del control de canal: quién, cuándo, de qué estado a cuál y por qué. Sin datos personales.</summary>
public sealed class CampaignChannelControlHistoryConfiguration
    : IEntityTypeConfiguration<CampaignChannelControlHistoryEntry>
{
    public void Configure(EntityTypeBuilder<CampaignChannelControlHistoryEntry> builder)
    {
        builder.ToTable("CampaignChannelControlHistory");
        builder.HasKey(h => h.Id);
        builder.Property(h => h.Id).ValueGeneratedNever();
        builder.Property(h => h.ControlId).IsRequired();
        builder.Property(h => h.TenantId).IsRequired();
        builder.Property(h => h.Channel).HasConversion<int>().IsRequired();
        builder.Property(h => h.FromState).HasConversion<int>().IsRequired();
        builder.Property(h => h.ToState).HasConversion<int>().IsRequired();
        builder.Property(h => h.ReasonCode).HasMaxLength(ChannelControlReason.MaxCodeLength).IsRequired();
        builder.Property(h => h.ReasonNote).HasMaxLength(ChannelControlReason.MaxNoteLength);
        builder.Property(h => h.BlockedUntilUtc);
        builder.Property(h => h.SetBy).HasMaxLength(64).IsRequired();
        builder.Property(h => h.AtUtc).IsRequired();
        builder.Property(h => h.RunId);

        builder
            .HasIndex(h => new
            {
                h.TenantId,
                h.Channel,
                h.AtUtc,
            })
            .HasDatabaseName("IX_CampaignChannelControlHistory_TenantId_Channel_AtUtc");
    }
}
