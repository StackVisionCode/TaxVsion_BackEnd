using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Configurations;

public sealed class SignatureRequestRetentionConfiguration : IEntityTypeConfiguration<SignatureRequestRetention>
{
    public void Configure(EntityTypeBuilder<SignatureRequestRetention> builder)
    {
        builder.ToTable("SignatureRequestRetentions");
        builder.HasKey(retention => retention.Id);
        builder.Property(retention => retention.Id).ValueGeneratedNever();
    }
}
