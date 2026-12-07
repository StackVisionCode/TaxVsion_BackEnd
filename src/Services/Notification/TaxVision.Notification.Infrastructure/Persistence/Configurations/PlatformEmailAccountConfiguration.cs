using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Notification.Domain.Emailing.Accounts;

namespace TaxVision.Notification.Infrastructure.Persistence.Configurations;

public sealed class PlatformEmailAccountConfiguration : IEntityTypeConfiguration<PlatformEmailAccount>
{
    public void Configure(EntityTypeBuilder<PlatformEmailAccount> builder)
    {
        builder.ToTable("PlatformEmailAccounts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Code).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Version).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => x.Code).IsUnique().HasDatabaseName("UX_PlatformEmailAccounts_Code");

        // Cifrado (base64) o valor visible; el anterior solo para la rotación de 24 h.
        builder.OwnsMany(
            x => x.Fields,
            field =>
            {
                field.ToTable("PlatformEmailAccountFields");
                field.WithOwner().HasForeignKey("AccountId");
                field.Property<int>("Id").ValueGeneratedOnAdd();
                field.HasKey("Id");
                field.Property(x => x.Name).HasMaxLength(50).IsRequired();
                field.Property(x => x.IsSecret).IsRequired();
                field.Property(x => x.Value).HasMaxLength(2000).IsRequired();
                field.Property(x => x.Hint).HasMaxLength(4);
                field.Property(x => x.PreviousValue).HasMaxLength(2000);
                field.Property(x => x.PreviousValidUntilUtc);
                field.HasIndex("AccountId", nameof(PlatformEmailAccountField.Name)).IsUnique();
            }
        );
        builder.Navigation(x => x.Fields).HasField("_fields").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
