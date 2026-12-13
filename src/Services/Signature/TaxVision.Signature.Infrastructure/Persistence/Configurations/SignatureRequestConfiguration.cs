using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Infrastructure.Persistence.Configurations;

public sealed class SignatureRequestConfiguration : IEntityTypeConfiguration<SignatureRequest>
{
    public void Configure(EntityTypeBuilder<SignatureRequest> builder)
    {
        builder.ToTable("SignatureRequests");
        builder.HasKey(request => request.Id);

        // Puentes obsoletos de F8: se calculan de Documents, no son columnas.
#pragma warning disable CS0618
        builder.Ignore(request => request.OriginalFileId);
        builder.Ignore(request => request.DocumentHashPre);
        builder.Ignore(request => request.SealedFileId);
        builder.Ignore(request => request.DocumentHashPost);
#pragma warning restore CS0618

        builder.Property(request => request.TenantId).IsRequired();
        builder.Property(request => request.CreatedByUserId).IsRequired();

        builder.Property(request => request.Title).HasMaxLength(SignatureRequest.MaxTitleLength).IsRequired();
        builder.Property(request => request.Description).HasMaxLength(SignatureRequest.MaxDescriptionLength);

        builder.Property(request => request.Category).HasMaxLength(64).IsRequired();
        builder.Property(request => request.DisplayTimeZoneId).HasMaxLength(64);
        builder.Property(request => request.Status).HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.Property(request => request.CertificateFileId);

        // ID público legible; único en toda la plataforma. Las solicitudes anteriores quedan en null.
        builder
            .Property(request => request.PublicReference)
            .HasConversion(reference => reference!.Value, value => RequestReference.Create(value).Value)
            .HasMaxLength(RequestReference.Length);
        builder
            .HasIndex(request => request.PublicReference)
            .IsUnique()
            .HasFilter("[PublicReference] IS NOT NULL")
            .HasDatabaseName("UX_SignatureRequests_PublicReference");

        // P-18 — correlación de negocio con el origen (owned VO, nullable). Índice único filtrado para
        // idempotencia: una sola solicitud por (tenant, servicio, id de origen).
        builder.OwnsOne(
            request => request.ExternalReference,
            reference =>
            {
                reference
                    .Property(r => r.SourceService)
                    .HasColumnName("ExternalReference_SourceService")
                    .HasMaxLength(64);
                reference.Property(r => r.SourceType).HasColumnName("ExternalReference_SourceType").HasMaxLength(64);
                reference.Property(r => r.SourceId).HasColumnName("ExternalReference_SourceId").HasMaxLength(128);
                reference
                    .HasIndex(r => new { r.SourceService, r.SourceId })
                    .IsUnique()
                    .HasFilter("[ExternalReference_SourceId] IS NOT NULL")
                    .HasDatabaseName("UX_SignatureRequests_ExternalReference");
            }
        );

        builder.Property(request => request.RequiresSequentialSigning).IsRequired();
        builder.Property(request => request.RequiresConsent).IsRequired();
        builder.Property(request => request.GenerateCertificate).IsRequired();
        builder
            .Property(request => request.CertificateGenerationMode)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();
        builder.Property(request => request.SendSealedDocumentToSigners).IsRequired();
        builder.Property(request => request.SendCertificateToSigners).IsRequired();

        // F7 — copia inmediata al firmar (flag + audiencia owned).
        builder.Property(request => request.SendPartialCopyOnEachSignature).IsRequired();
        builder.OwnsOne(
            request => request.PartialCopyAudience,
            audience =>
            {
                audience
                    .Property(a => a.Kind)
                    .HasConversion<string>()
                    .HasColumnName("PartialCopyAudience_Kind")
                    .HasMaxLength(16)
                    .IsRequired();
                audience
                    .Property(a => a.SpecificSignerIdsCsv)
                    .HasColumnName("PartialCopyAudience_SpecificSignerIdsCsv")
                    .HasMaxLength(4000)
                    .IsRequired();
            }
        );

        // F7 — expiración opcional. Nullable salvo el flag maestro.
        builder.Property(request => request.ExpirationEnabled).IsRequired();
        builder.Property(request => request.TokenExpirationHours);
        builder.Property(request => request.ExpiresAtUtc);
        builder.Property(request => request.RevocationEpoch).IsRequired();

        builder.Property(request => request.CreatedAtUtc).IsRequired();
        builder.Property(request => request.UpdatedAtUtc).IsRequired();

        // Firmas, expiración y rechazo en paralelo: el segundo guardado choca en vez de pisar al primero.
        builder.Property(request => request.RowVersion).IsRowVersion();
        builder.Property(request => request.SealingFailedAtUtc);

        // Practitioner PIN — sólo el hash serializado. Sin índices; nunca se busca por PIN.
        builder.Property(request => request.PractitionerPinHash).HasMaxLength(512);
        builder.Property(request => request.PractitionerPinSetByUserId);
        builder.Property(request => request.PractitionerPinSetAtUtc);

        // Preparer identity — owned VO. Compat con Form 8879 §V y POA.
        builder.OwnsOne(
            request => request.Preparer,
            preparer =>
            {
                preparer
                    .Property(p => p.PtinOrEfin)
                    .HasColumnName("Preparer_PtinOrEfin")
                    // F3-01 (SP-31): cabe el valor cifrado.
                    .HasMaxLength(256);
                preparer
                    .Property(p => p.DisplayName)
                    .HasColumnName("Preparer_DisplayName")
                    .HasMaxLength(PreparerInfo.MaxDisplayNameLength);
                preparer
                    .Property(p => p.TitleLabel)
                    .HasColumnName("Preparer_TitleLabel")
                    .HasMaxLength(PreparerInfo.MaxTitleLabelLength);
                // A1 — quién es el preparer. Nullable: las solicitudes anteriores no lo tienen.
                preparer.Property(p => p.UserId).HasColumnName("Preparer_UserId");
                // Retiro / cambio de preparador / candidatos: búsquedas por usuario preparador.
                preparer
                    .HasIndex(p => p.UserId)
                    .HasFilter("[Preparer_UserId] IS NOT NULL")
                    .HasDatabaseName("IX_SignatureRequests_Preparer_UserId");
            }
        );
        builder.Property(request => request.PreparerSignedByUserId);
        builder.Property(request => request.PreparerSignedAtUtc);
        builder.Property(request => request.PreparerSignatureFileId);

        builder
            .HasMany(request => request.PreparerFields)
            .WithOne()
            .HasForeignKey(field => field.SignatureRequestId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Metadata.FindNavigation(nameof(SignatureRequest.PreparerFields))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);

        // Fase 5: reminders schedule state.
        builder.Property(request => request.LastReminderSentAtUtc);
        builder.Property(request => request.RemindersSent).IsRequired();
        builder.Property(request => request.AutoRemindersEnabled).IsRequired();
        builder.Property(request => request.ReminderIntervalHours).IsRequired();

        // Fase 9: legal hold.
        builder.Property(request => request.LegalHold).IsRequired();
        builder.Property(request => request.LegalHoldReason).HasMaxLength(SignatureRequest.MaxLegalHoldReasonLength);
        builder.Property(request => request.LegalHoldPlacedByUserId);
        builder.Property(request => request.LegalHoldPlacedAtUtc);
        builder.Property(request => request.LegalHoldLiftedByUserId);
        builder.Property(request => request.LegalHoldLiftedAtUtc);
        builder.HasIndex(request => new { request.TenantId, request.LegalHold });

        // Índices críticos para las queries del historial (Fase 5) y schedulers.
        builder.HasIndex(request => new { request.TenantId, request.Status });
        builder.HasIndex(request => new { request.TenantId, request.CreatedAtUtc });
        builder.HasIndex(request => new { request.TenantId, request.ExpiresAtUtc });
        // Resumen del widget de firmas: conteos por estado y período sin leer la tabla.
        builder
            .HasIndex(request => new
            {
                request.TenantId,
                request.Status,
                request.CompletedAtUtc,
            })
            .IncludeProperties(request => new
            {
                request.SentAtUtc,
                request.ExpiresAtUtc,
                request.ExpiredAtUtc,
                request.CanceledAtUtc,
                request.CreatedByUserId,
            });

        // Índice FILTRADO para el ReadyReconciliationScheduler: su barrido es cross-tenant
        // (WHERE Status='Draft' AND CreatedAtUtc < cutoff), así que los índices tenant-leading de
        // arriba no le sirven. Este solo contiene las filas Draft (poquísimas y transitorias), así
        // que el barrido es un seek diminuto y no un scan, incluso con la tabla enorme.
        builder
            .HasIndex(request => request.CreatedAtUtc)
            .HasFilter("[Status] = 'Draft'")
            .HasDatabaseName("IX_SignatureRequests_Draft_CreatedAtUtc");

        builder
            .HasMany(request => request.Signers)
            .WithOne()
            .HasForeignKey(signer => signer.SignatureRequestId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Metadata.FindNavigation(nameof(SignatureRequest.Signers))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);

        builder
            .HasMany(request => request.Documents)
            .WithOne()
            .HasForeignKey(document => document.SignatureRequestId)
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Metadata.FindNavigation(nameof(SignatureRequest.Documents))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);

        builder
            .HasMany(request => request.CustomerCopies)
            .WithOne()
            .HasForeignKey(copy => copy.SignatureRequestId)
            .OnDelete(DeleteBehavior.Cascade);
        builder
            .Metadata.FindNavigation(nameof(SignatureRequest.CustomerCopies))!
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}
