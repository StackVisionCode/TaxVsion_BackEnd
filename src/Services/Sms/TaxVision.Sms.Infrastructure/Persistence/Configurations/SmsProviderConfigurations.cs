using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Sms.Domain.Providers;

namespace TaxVision.Sms.Infrastructure.Persistence.Configurations;

public sealed class SmsProviderAccountConfiguration : IEntityTypeConfiguration<SmsProviderAccount>
{
    public void Configure(EntityTypeBuilder<SmsProviderAccount> builder)
    {
        builder.ToTable("SmsProviderAccounts");
        builder.HasKey(x => x.Id);
        builder.Ignore(x => x.DomainEvents);
        builder.Property(x => x.Code).HasMaxLength(30).IsRequired();
        builder.Property(x => x.CredentialsVersion).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => x.Code).IsUnique().HasDatabaseName("UX_SmsProviderAccounts_Code");

        // Cifrado (base64) o valor visible; el anterior solo para la rotación de 24 h.
        builder.OwnsMany(
            x => x.Fields,
            field =>
            {
                field.ToTable("SmsProviderAccountFields");
                field.WithOwner().HasForeignKey("AccountId");
                field.Property<int>("Id").ValueGeneratedOnAdd();
                field.HasKey("Id");
                field.Property(x => x.Name).HasMaxLength(50).IsRequired();
                field.Property(x => x.IsSecret).IsRequired();
                field.Property(x => x.Value).HasMaxLength(2000).IsRequired();
                field.Property(x => x.Hint).HasMaxLength(4);
                field.Property(x => x.PreviousValue).HasMaxLength(2000);
                field.Property(x => x.PreviousValidUntilUtc);
                field.HasIndex("AccountId", nameof(SmsProviderField.Name)).IsUnique();
            }
        );
        builder.Navigation(x => x.Fields).HasField("_fields").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class SmsRoutingPolicyConfiguration : IEntityTypeConfiguration<SmsRoutingPolicy>
{
    public void Configure(EntityTypeBuilder<SmsRoutingPolicy> builder)
    {
        builder.ToTable("SmsRoutingPolicies");
        builder.HasKey(x => x.Id);
        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.Order);
        builder.Property(x => x.Key).HasMaxLength(20).IsRequired();
        builder.Property(x => x.ProviderCodes).HasMaxLength(200).IsRequired();
        builder.Property(x => x.CodeSending).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => x.Key).IsUnique().HasDatabaseName("UX_SmsRoutingPolicies_Key");
    }
}
