using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.PaymentApp.Domain.PlatformProviders;

namespace TaxVision.PaymentApp.Infrastructure.Persistence.Configurations;

public sealed class PlatformPaymentProviderConfiguration : IEntityTypeConfiguration<PlatformPaymentProvider>
{
    public void Configure(EntityTypeBuilder<PlatformPaymentProvider> builder)
    {
        builder.ToTable("PlatformPaymentProviders");
        builder.HasKey(x => x.Id);
        builder.Ignore(x => x.DomainEvents);
        builder.Property(x => x.Code).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Mode).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(x => x.CredentialsVersion).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => x.Code).IsUnique().HasDatabaseName("UX_PlatformPaymentProviders_Code");

        // Cifrado (base64) o valor visible; el anterior solo para la rotación de 24 h.
        builder.OwnsMany(
            x => x.Fields,
            field =>
            {
                field.ToTable("PlatformPaymentProviderFields");
                field.WithOwner().HasForeignKey("ProviderId");
                field.Property<int>("Id").ValueGeneratedOnAdd();
                field.HasKey("Id");
                field.Property(x => x.Name).HasMaxLength(50).IsRequired();
                field.Property(x => x.IsSecret).IsRequired();
                field.Property(x => x.Value).HasMaxLength(2000).IsRequired();
                field.Property(x => x.Hint).HasMaxLength(4);
                field.Property(x => x.PreviousValue).HasMaxLength(2000);
                field.Property(x => x.PreviousValidUntilUtc);
                field.HasIndex("ProviderId", nameof(PlatformProviderField.Name)).IsUnique();
            }
        );
        builder.Navigation(x => x.Fields).HasField("_fields").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
