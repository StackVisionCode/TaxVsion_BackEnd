using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Codes.Domain.Definitions;

namespace TaxVision.Growth.Infrastructure.Persistence.Configurations.Codes;

// Fila única de la plataforma (sin oficina); la migración siembra CodeDiscountCapSettings.Defaults().
public sealed class CodeDiscountCapSettingsConfiguration : IEntityTypeConfiguration<CodeDiscountCapSettings>
{
    public void Configure(EntityTypeBuilder<CodeDiscountCapSettings> builder)
    {
        builder.ToTable("CodeDiscountCapSettings", GrowthSchemas.Codes);
        builder.HasKey(settings => settings.Id);
        builder.Property(settings => settings.Id).ValueGeneratedNever();
        builder.Property(settings => settings.MaxPercentageBasisPoints).IsRequired();
        builder.Property(settings => settings.MaxFixedAmountCents).IsRequired();
        builder.Property(settings => settings.UpdatedByUserId).IsRequired();
        builder.Property(settings => settings.UpdatedAtUtc).HasColumnType("datetime2(7)").IsRequired();
        builder.HasData(CodeDiscountCapSettings.Defaults());
    }
}
