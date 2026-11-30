using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Infrastructure.Persistence.Configurations;

/// <summary>COM-017: los textos en/es van en cuatro columnas opcionales de la misma tabla.</summary>
public static class LocalizedLabelMapping
{
    public static void MapLabels<TOwner>(
        this EntityTypeBuilder<TOwner> builder,
        System.Linq.Expressions.Expression<Func<TOwner, LocalizedLabel?>> navigation
    )
        where TOwner : class =>
        builder.OwnsOne(
            navigation,
            labels =>
            {
                labels
                    .Property(label => label.EnName)
                    .HasColumnName("LabelEnName")
                    .HasMaxLength(LocalizedLabel.MaxNameLength);
                labels
                    .Property(label => label.EnDescription)
                    .HasColumnName("LabelEnDescription")
                    .HasMaxLength(LocalizedLabel.MaxDescriptionLength);
                labels
                    .Property(label => label.EsName)
                    .HasColumnName("LabelEsName")
                    .HasMaxLength(LocalizedLabel.MaxNameLength);
                labels
                    .Property(label => label.EsDescription)
                    .HasColumnName("LabelEsDescription")
                    .HasMaxLength(LocalizedLabel.MaxDescriptionLength);
            }
        );
}
