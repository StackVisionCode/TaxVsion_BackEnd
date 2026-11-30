using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Configurations;

/// <summary>CMP-019: una fila por oficina y canal (Push o In-App) y su historial de transiciones.</summary>
public sealed class CampaignChannelControlConfiguration : IEntityTypeConfiguration<CampaignChannelControl>
{
    public void Configure(EntityTypeBuilder<CampaignChannelControl> builder)
    {
        builder.Ignore(c => c.DomainEvents);

        builder.ToTable("CampaignChannelControls");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.TenantId).IsRequired();
        builder.Property(c => c.Channel).HasConversion<int>().IsRequired();
        builder.Property(c => c.State).HasConversion<int>().IsRequired();
        builder.Property(c => c.ReasonCode).HasMaxLength(ChannelControlReason.MaxCodeLength);
        builder.Property(c => c.ReasonNote).HasMaxLength(ChannelControlReason.MaxNoteLength);
        builder.Property(c => c.BlockedUntilUtc);
        builder.Property(c => c.SetBy).HasMaxLength(64).IsRequired();
        builder.Property(c => c.SetAtUtc).IsRequired();
        builder.Property(c => c.LastSignalRunId);
        builder.Property(c => c.LastSignalAtUtc);
        builder.Property(c => c.RowVersion).IsRowVersion();

        builder
            .HasIndex(c => new { c.TenantId, c.Channel })
            .IsUnique()
            .HasDatabaseName("UX_CampaignChannelControls_TenantId_Channel");

        builder.HasMany(c => c.History).WithOne().HasForeignKey(h => h.ControlId).OnDelete(DeleteBehavior.Cascade);
        builder
            .Metadata.FindNavigation(nameof(CampaignChannelControl.History))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}
