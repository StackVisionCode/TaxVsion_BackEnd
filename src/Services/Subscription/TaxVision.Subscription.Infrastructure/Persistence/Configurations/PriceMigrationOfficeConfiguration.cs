using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Migrations;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class PriceMigrationOfficeConfiguration : IEntityTypeConfiguration<PriceMigrationOffice>
{
    public void Configure(EntityTypeBuilder<PriceMigrationOffice> builder)
    {
        builder.ToTable("PriceMigrationOffices");
        builder.HasKey(office => office.Id);
        builder.Property(office => office.Id).ValueGeneratedNever();
        builder.Property(office => office.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(office => office.Detail).HasMaxLength(200);
        builder.HasIndex(office => new { office.PriceMigrationId, office.TenantId }).IsUnique();
    }
}
