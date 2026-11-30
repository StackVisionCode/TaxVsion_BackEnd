using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Configurations;

/// <summary>Política de plataforma de Push e In-App: una fila sin oficina y su historial de cambios.</summary>
public sealed class FreeChannelPolicyConfiguration : IEntityTypeConfiguration<FreeChannelPolicy>
{
    public void Configure(EntityTypeBuilder<FreeChannelPolicy> builder)
    {
        builder.Ignore(p => p.DomainEvents);
        builder.Ignore(p => p.Limits);

        builder.ToTable("FreeChannelPolicies");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Mode).HasConversion<int>().IsRequired();
        builder.Property(p => p.PushPerDay).IsRequired();
        builder.Property(p => p.PushPerSevenDays).IsRequired();
        builder.Property(p => p.InAppPerDay).IsRequired();
        builder.Property(p => p.InAppPerSevenDays).IsRequired();
        builder.Property(p => p.PushQuietHoursStart).IsRequired();
        builder.Property(p => p.PushQuietHoursEnd).IsRequired();
        builder.Property(p => p.MinimumRecurrenceHours).IsRequired();
        builder.Property(p => p.DeviceFreshnessDays).IsRequired();
        builder.Property(p => p.InvalidTokenSignalEnabled).IsRequired();
        // Encendidos por defecto en la base; EF siempre escribe el valor para no perder un apagado.
        builder.Property(p => p.PushEnabled).IsRequired().HasDefaultValue(true).ValueGeneratedNever();
        builder.Property(p => p.InAppEnabled).IsRequired().HasDefaultValue(true).ValueGeneratedNever();
        builder.Property(p => p.UpdatedAtUtc).IsRequired();
        builder.Property(p => p.UpdatedBy).IsRequired();
        builder.Property(p => p.Version).IsRowVersion();

        builder.HasMany(p => p.Changes).WithOne().HasForeignKey(c => c.PolicyId).OnDelete(DeleteBehavior.Cascade);
        builder
            .Metadata.FindNavigation(nameof(FreeChannelPolicy.Changes))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}
