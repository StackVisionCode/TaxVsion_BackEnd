using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Documents.Domain.Offices;

namespace TaxVision.Documents.Infrastructure.Persistence.Configurations;

public sealed class OfficeLanguageRefConfiguration : IEntityTypeConfiguration<OfficeLanguageRef>
{
    public void Configure(EntityTypeBuilder<OfficeLanguageRef> builder)
    {
        builder.ToTable("OfficeLanguageRefs", DocumentsSchemas.Documents);
        builder.HasKey(x => x.TenantId);
        builder.Property(x => x.TenantId).ValueGeneratedNever();
        builder.Property(x => x.Language).HasMaxLength(OfficeLanguageRef.LanguageMaxLength).IsRequired();
        builder.Property(x => x.ProfileVersion).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();
    }
}
