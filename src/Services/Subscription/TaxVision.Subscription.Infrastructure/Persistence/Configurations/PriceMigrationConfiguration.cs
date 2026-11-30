using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Migrations;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class PriceMigrationConfiguration : IEntityTypeConfiguration<PriceMigration>
{
    public void Configure(EntityTypeBuilder<PriceMigration> builder)
    {
        builder.ToTable("PriceMigrations");
        builder.HasKey(migration => migration.Id);
        builder.Ignore(migration => migration.DomainEvents);
        builder.Property(migration => migration.ConceptKind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(migration => migration.ConceptCode).HasMaxLength(50).IsRequired();
        builder.Property(migration => migration.ConceptName).HasMaxLength(200).IsRequired();
        builder.Property(migration => migration.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(migration => migration.Reason).HasMaxLength(PriceMigration.MaxReasonLength).IsRequired();
        builder.Property(migration => migration.CancelReason).HasMaxLength(PriceMigration.MaxReasonLength);
        builder.Property(migration => migration.RowVersion).IsRowVersion();
        builder.HasIndex(migration => new { migration.Status, migration.CreatedAtUtc });

        builder
            .HasMany(migration => migration.Offices)
            .WithOne()
            .HasForeignKey(office => office.PriceMigrationId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(migration => migration.Offices).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
