using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Metrics;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

public sealed class MrrMonthlySnapshotConfiguration : IEntityTypeConfiguration<MrrMonthlySnapshot>
{
    public void Configure(EntityTypeBuilder<MrrMonthlySnapshot> builder)
    {
        builder.ToTable("MrrMonthlySnapshots");
        builder.HasKey(snapshot => snapshot.Id);
        builder.Property(snapshot => snapshot.Id).ValueGeneratedNever();
        builder.Ignore(snapshot => snapshot.DomainEvents);
        builder.Ignore(snapshot => snapshot.ArrCents);
        builder
            .Property(snapshot => snapshot.Currency)
            .HasMaxLength(MrrMonthlySnapshot.CurrencyMaxLength)
            .IsFixedLength()
            .IsRequired();
        // Una foto por mes y moneda: un segundo intento del job choca aquí.
        builder.HasIndex(snapshot => new { snapshot.MonthStartUtc, snapshot.Currency }).IsUnique();

        builder
            .HasMany(snapshot => snapshot.Offices)
            .WithOne()
            .HasForeignKey(office => office.SnapshotId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(snapshot => snapshot.Offices).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class MrrMonthlySnapshotOfficeConfiguration : IEntityTypeConfiguration<MrrMonthlySnapshotOffice>
{
    public void Configure(EntityTypeBuilder<MrrMonthlySnapshotOffice> builder)
    {
        builder.ToTable("MrrMonthlySnapshotOffices");
        builder.HasKey(office => office.Id);
        builder.Property(office => office.Id).ValueGeneratedNever();
        builder.HasIndex(office => new { office.SnapshotId, office.TenantId }).IsUnique();
    }
}
