using System.Text.Json;
using BuildingBlocks.Contracts.Discounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Infrastructure.Persistence.Configurations;

public sealed class SaaSPaymentConfiguration : IEntityTypeConfiguration<SaaSPayment>
{
    public void Configure(EntityTypeBuilder<SaaSPayment> builder)
    {
        builder.ToTable("SaaSPayments");
        builder.HasKey(payment => payment.Id);
        builder.Ignore(payment => payment.DomainEvents);

        builder.Property(payment => payment.TenantId).IsRequired();

        builder
            .Property(payment => payment.IdempotencyKey)
            .HasConversion(key => key.Value, value => IdempotencyKey.Create(value).Value)
            .HasColumnName("IdempotencyKey")
            .HasMaxLength(200)
            .IsRequired();
        builder
            .HasIndex(payment => payment.IdempotencyKey)
            .IsUnique()
            .HasDatabaseName("UX_SaaSPayments_IdempotencyKey");

        builder.OwnsOne(
            payment => payment.Amount,
            money =>
            {
                money.Property(m => m.AmountCents).HasColumnName("AmountCents").IsRequired();
                money.Property(m => m.Currency).HasColumnName("Currency").HasMaxLength(3).IsRequired();
            }
        );

        // Opcional: las dos columnas van juntas o van nulas las dos, que es como EF materializa un
        // OwnsOne ausente. Mismo patrón que ExternalChargeReference.
        builder.OwnsOne(
            payment => payment.Breakdown,
            breakdown =>
            {
                breakdown.Property(b => b.Quantity).HasColumnName("BreakdownQuantity");
                breakdown.Property(b => b.UnitAmountCents).HasColumnName("BreakdownUnitAmountCents");
            }
        );

        builder.OwnsOne(
            payment => payment.Concept,
            concept =>
            {
                concept.Property(c => c.Code).HasColumnName("ConceptCode").HasMaxLength(50);
                concept.Property(c => c.DisplayName).HasColumnName("ConceptDisplayName").HasMaxLength(200);
            }
        );

        builder.Property(payment => payment.Type).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(payment => payment.TargetAggregateId).IsRequired();
        builder.Property(payment => payment.ProviderCode).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(payment => payment.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(payment => payment.ChargebackOutcome).HasConversion<string>().HasMaxLength(10);

        builder.OwnsOne(
            payment => payment.ExternalChargeReference,
            reference =>
            {
                reference
                    .Property(r => r.Provider)
                    .HasColumnName("ExternalChargeProvider")
                    .HasConversion<string>()
                    .HasMaxLength(30);
                reference.Property(r => r.Value).HasColumnName("ExternalChargeReference").HasMaxLength(200);
                // Un cobro del proveedor corresponde a un solo pago (PAY-4).
                reference
                    .HasIndex(r => new { r.Provider, r.Value })
                    .IsUnique()
                    .HasFilter("[ExternalChargeReference] IS NOT NULL")
                    .HasDatabaseName("UX_SaaSPayments_ExternalChargeProvider_Reference");
            }
        );

        builder
            .Property(payment => payment.StatementDescriptor)
            .HasConversion(descriptor => descriptor.Value, value => StatementDescriptor.Create(value).Value)
            .HasColumnName("StatementDescriptor")
            .HasMaxLength(22)
            .IsRequired();

        builder.Property(payment => payment.NextActionType).HasMaxLength(100);
        builder.Property(payment => payment.NextActionUrl).HasMaxLength(2000);
        builder.Property(payment => payment.FailureCode).HasMaxLength(100);
        builder.Property(payment => payment.FailureReason).HasMaxLength(1000);
        // "acción:clave" de la última acción del operador (idempotencia de NEW-PAY-04/05).
        builder.Property(payment => payment.LastOperatorActionKey).HasMaxLength(80);

        builder.Property(payment => payment.CodeReservationId);
        builder.Property(payment => payment.CodeReservationPaymentId);
        builder.Property(payment => payment.DiscountAmountCents);
        builder.Property(payment => payment.DiscountSource).HasMaxLength(20);
        builder.Property(payment => payment.DiscountLabel).HasMaxLength(SaaSPayment.DiscountLabelMaxLength);
        // Datos del descuento para el recibo, como JSON en una sola columna (null sin descuento y en cobros viejos).
        builder
            .Property(payment => payment.DiscountTerms)
            .HasConversion(
                terms => terms == null ? null : JsonSerializer.Serialize(terms, (JsonSerializerOptions?)null),
                json =>
                    json == null
                        ? null
                        : JsonSerializer.Deserialize<ChargeDiscountTerms>(json, (JsonSerializerOptions?)null)
            )
            .HasMaxLength(400);
        builder.Property(payment => payment.PromotionSnapshotHash).HasMaxLength(64);

        // PayFlow (Fase 8) — OnboardingId nullable, único cuando presente (un solo checkout
        // inicial por onboarding); reusa el patrón idempotente vía IdempotencyKey para replays.
        builder.Property(payment => payment.OnboardingId);
        builder.Property(payment => payment.ReferralDeclared);
        builder.Property(payment => payment.ReceiptFileId);

        // Detalle del cobro cuando cobra varias cosas (pasar a anual: plan, add-ons, asientos).
        builder.OwnsMany(
            payment => payment.Lines,
            line =>
            {
                line.ToTable("SaaSPaymentLines");
                line.WithOwner().HasForeignKey("SaaSPaymentId");
                line.HasKey(l => l.Id);
                line.Property(l => l.Id).ValueGeneratedNever();
                line.Property(l => l.Description).HasMaxLength(SaaSPaymentLine.DescriptionMaxLength).IsRequired();
                line.Property(l => l.Quantity).IsRequired();
                line.Property(l => l.UnitAmountCents).IsRequired();
                line.Property(l => l.TargetKind).HasMaxLength(SaaSPaymentLine.TargetKindMaxLength);
                // PRC-03: detalle del recibo; null en los cobros de antes.
                line.Property(l => l.BillingCycle).HasMaxLength(SaaSPaymentLine.BillingCycleMaxLength);
                line.Property(l => l.Detail).HasMaxLength(SaaSPaymentLine.DetailMaxLength);
                line.Property(l => l.DetailEs).HasMaxLength(SaaSPaymentLine.DetailMaxLength);
                line.Ignore(l => l.AmountCents);
            }
        );
        builder.Navigation(payment => payment.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Códigos de descuento del cobro (alta: promo y regalo), para compensar cada canje si se reembolsa.
        builder.OwnsMany(
            payment => payment.Promotions,
            promotion =>
            {
                promotion.ToTable("SaaSPaymentPromotions");
                promotion.WithOwner().HasForeignKey("SaaSPaymentId");
                promotion.HasKey(p => p.Id);
                promotion.Property(p => p.Id).ValueGeneratedNever();
                promotion.Property(p => p.CodeReservationId).IsRequired();
                promotion.Property(p => p.DiscountAmountCents).IsRequired();
                promotion
                    .Property(p => p.PromotionSnapshotHash)
                    .HasMaxLength(SaaSPaymentPromotion.SnapshotHashMaxLength);
                promotion.Property(p => p.Order).IsRequired();
                promotion
                    .HasIndex(p => p.CodeReservationId)
                    .HasDatabaseName("IX_SaaSPaymentPromotions_CodeReservationId");
            }
        );
        builder.Navigation(payment => payment.Promotions).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Property(payment => payment.ReceiptOwnerTenantId);
        builder
            .HasIndex(payment => payment.OnboardingId)
            .IsUnique()
            .HasFilter("[OnboardingId] IS NOT NULL")
            .HasDatabaseName("UX_SaaSPayments_OnboardingId");

        builder.Property(payment => payment.ProviderCheckoutSessionId).HasMaxLength(200);
        // El id de sesión del proveedor es global: una sesión, un pago (PAY-4).
        builder
            .HasIndex(payment => payment.ProviderCheckoutSessionId)
            .IsUnique()
            .HasFilter("[ProviderCheckoutSessionId] IS NOT NULL")
            .HasDatabaseName("UX_SaaSPayments_ProviderCheckoutSessionId");

        builder.Property(payment => payment.RowVersion).IsRowVersion();

        // Revisión manual de éxitos del proveedor que no se aplicaron (PAY-1).
        builder.Property(payment => payment.ReviewReasonCode).HasMaxLength(50);
        builder.Property(payment => payment.ReviewProviderReference).HasMaxLength(200);
        builder.Property(payment => payment.ReviewPaidCurrency).HasMaxLength(3);
        builder.Property(payment => payment.ReviewResolution).HasMaxLength(50);
        builder
            .HasIndex(payment => payment.ReviewRequiredAtUtc)
            .HasFilter("[ReviewRequiredAtUtc] IS NOT NULL AND [ReviewResolvedAtUtc] IS NULL")
            .HasDatabaseName("IX_SaaSPayments_ReviewPending");

        builder
            .HasIndex(payment => new { payment.TenantId, payment.Status })
            .HasDatabaseName("IX_SaaSPayments_TenantId_Status");

        // El historial del tenant pagina por fecha descendente; sin este índice es un scan por tenant.
        builder
            .HasIndex(payment => new { payment.TenantId, payment.CreatedAtUtc })
            .HasDatabaseName("IX_SaaSPayments_TenantId_CreatedAtUtc");

        builder
            .HasIndex(payment => payment.NextRetryAtUtc)
            .HasFilter("[Status] = 'Failed' AND [NextRetryAtUtc] IS NOT NULL")
            .HasDatabaseName("IX_SaaSPayments_Status_NextRetry");

        builder
            .HasMany(payment => payment.Attempts)
            .WithOne()
            .HasForeignKey(attempt => attempt.SaaSPaymentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(payment => payment.Attempts).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder
            .HasMany(payment => payment.Refunds)
            .WithOne()
            .HasForeignKey(refund => refund.SaaSPaymentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(payment => payment.Refunds).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder
            .HasMany(payment => payment.RefundRequests)
            .WithOne()
            .HasForeignKey(request => request.SaaSPaymentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(payment => payment.RefundRequests).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
