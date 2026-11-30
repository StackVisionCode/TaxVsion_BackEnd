using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Application.Categories;
using TaxVision.Signature.Application.Documents.Verification;
using TaxVision.Signature.Application.Limits;
using TaxVision.Signature.Domain.Projections;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Settings;
using Wolverine;

namespace TaxVision.Signature.Application.Requests.Commands.Create;

/// <summary>
/// Fases: (1) factory del aggregate, (2) si el archivo ya está disponible en CloudStorage
/// se revisa en el servidor (un PDF inválido corta la creación), (3) persistir, (4) publicar el evento.
/// La disponibilidad del documento es un flag derivado — no mueve el Status.
/// </summary>
public static class CreateSignatureRequestHandler
{
    public static async Task<Result<SignatureRequestResponse>> Handle(
        CreateSignatureRequestCommand cmd,
        ISignatureRequestRepository repository,
        IFileMetadataRefRepository fileRepository,
        ITenantSignatureSettingsRepository settingsRepository,
        ISignatureLimitsResolver limits,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ISignatureRequestListCacheInvalidator listCache,
        ISignatureCategoryResolver categoryResolver,
        ISignatureCloudStorageClient storage,
        IRequestDocumentVerifier verifier,
        ILogger<CreateSignatureRequestCommand> logger,
        ISignatureTemplateFileQuery templates,
        CancellationToken ct
    )
    {
        var policy = await limits.ResolveAsync(cmd.TenantId, ct);
        var documentCount = policy.ForRequests.CheckDocumentCount(cmd.Documents?.Count ?? 0);
        if (documentCount.IsFailure)
            return Result.Failure<SignatureRequestResponse>(documentCount.Error);

        // La categoría debe ser de sistema o una custom del tenant; se guarda con su nombre canónico.
        var category = await categoryResolver.ResolveAsync(cmd.TenantId, cmd.Category, ct);
        if (category.IsFailure)
            return Result.Failure<SignatureRequestResponse>(category.Error);

        // Overrides del preparador o, si no mandó valor, defaults del tenant.
        var settings = await settingsRepository.GetByTenantIdAsync(cmd.TenantId, ct);
        var remindersEnabled = cmd.AutoRemindersEnabled ?? settings?.RemindersEnabledByDefault ?? true;
        var reminderInterval =
            cmd.ReminderIntervalHours
            ?? settings?.DefaultReminderIntervalHoursValue
            ?? TenantSignatureSettings.DefaultReminderIntervalHours;
        // F7 — defaults de entrega.
        var sendSealed = cmd.SendSealedDocumentToSigners ?? settings?.SendSealedDocumentDefault ?? false;
        var sendPartial = cmd.SendPartialCopyOnEachSignature ?? settings?.SendPartialCopyDefault ?? false;
        var expirationEnabled = cmd.ExpirationEnabled ?? settings?.ExpirationEnabledByDefault ?? true;
        var tokenExpirationHours = cmd.TokenExpirationHours ?? policy.DefaultTokenHours;
        var generateCertificate = cmd.GenerateCertificate ?? settings?.GenerateCertificateByDefault ?? true;
        var sendCertificate = cmd.SendCertificateToSigners ?? settings?.SendCertificateToSignersDefault ?? false;
        // Consentimiento ESIGN/UETA: política legal del despacho, ON si no hay settings.
        var requiresConsent = cmd.RequiresConsent ?? settings?.RequiresConsentByDefault ?? true;

        var draftResult = CreateDraft(
            cmd,
            policy.ForRequests,
            category.Value,
            tokenExpirationHours,
            requiresConsent,
            generateCertificate,
            sendCertificate,
            remindersEnabled,
            reminderInterval,
            sendSealed,
            sendPartial,
            expirationEnabled
        );
        if (draftResult.IsFailure)
            return Result.Failure<SignatureRequestResponse>(draftResult.Error);

        var request = draftResult.Value;
        foreach (var documentInput in cmd.Documents!)
        {
            var addResult = request.AddDocument(
                policy.ForRequests,
                documentInput.OriginalFileId,
                documentInput.Title,
                documentInput.Note,
                footerMode: documentInput.FooterMode
            );
            if (addResult.IsFailure)
                return Result.Failure<SignatureRequestResponse>(addResult.Error);

            var verification = await VerifyIfFileAvailableAsync(
                request,
                addResult.Value,
                fileRepository,
                storage,
                verifier,
                logger,
                ct
            );
            if (verification.Kind == DocumentVerificationKind.Rejected)
                return Result.Failure<SignatureRequestResponse>(
                    DocumentVerificationErrors.Rejected(addResult.Value, verification.Rejection!)
                );
        }

        await PersistRequestAsync(request, repository, unitOfWork, ct);
        await listCache.InvalidateAsync(cmd.TenantId, ct);
        await PublishCreatedEventAsync(request, cmd, correlation, bus);
        await OriginalFileSources.DeclareAsync(
            bus,
            templates,
            request,
            [.. request.Documents.Select(document => document.OriginalFileId)],
            [],
            correlation.CorrelationId,
            ct
        );

        return Result.Success(SignatureRequestResponse.From(request));
    }

    // ============== Fase 1: factory del aggregate ==============

    private static Result<SignatureRequest> CreateDraft(
        CreateSignatureRequestCommand cmd,
        SignatureLimits limits,
        string category,
        int tokenExpirationHours,
        bool requiresConsent,
        bool generateCertificate,
        bool sendCertificate,
        bool autoRemindersEnabled,
        int reminderIntervalHours,
        bool sendSealed,
        bool sendPartial,
        bool expirationEnabled
    ) =>
        SignatureRequest.CreateDraft(
            limits: limits,
            tenantId: cmd.TenantId,
            createdByUserId: cmd.CreatedByUserId,
            title: cmd.Title,
            description: cmd.Description,
            category: category,
            tokenExpirationHours: tokenExpirationHours,
            requiresSequentialSigning: cmd.RequiresSequentialSigning,
            requiresConsent: requiresConsent,
            generateCertificate: generateCertificate,
            sendSealedDocumentToSigners: sendSealed,
            sendCertificateToSigners: sendCertificate,
            autoRemindersEnabled: autoRemindersEnabled,
            reminderIntervalHours: reminderIntervalHours,
            expirationEnabled: expirationEnabled,
            sendPartialCopyOnEachSignature: sendPartial,
            partialCopyAudience: cmd.PartialCopyAudience,
            certificateGenerationMode: cmd.CertificateGenerationMode
        );

    // ============== Fase 2: revisar el archivo si ya está disponible ==============
    // Cache-aside: la proyección local se alimenta por bus (FileAvailable). Si está Available
    // la usamos directa; si no, consultamos la fuente autoritaria por HTTP y resincronizamos
    // la proyección. Esto desbloquea casos donde el bus perdió el evento o la proyección
    // quedó stale (p.ej. Deleted mientras el file sigue vivo en CloudStorage).
    private static async Task<DocumentVerificationResult> VerifyIfFileAvailableAsync(
        SignatureRequest request,
        RequestDocument document,
        IFileMetadataRefRepository fileRepository,
        ISignatureCloudStorageClient storage,
        IRequestDocumentVerifier verifier,
        ILogger logger,
        CancellationToken ct
    )
    {
        var file = await fileRepository.GetByFileIdAsync(request.TenantId, document.OriginalFileId, ct);
        if (ExtractAvailableHash(file) is null)
        {
            // Proyección vacía o no-Available: pregunta a CloudStorage (fuente autoritaria).
            var hash = await ResyncFromCloudStorageAsync(
                request.TenantId,
                document.OriginalFileId,
                fileRepository,
                storage,
                logger,
                ct
            );
            if (hash is null)
                return DocumentVerificationResult.Deferred;
        }

        return await verifier.VerifyAsync(request, document.Id, ct);
    }

    private static string? ExtractAvailableHash(FileMetadataRef? file) =>
        file is not null && file.Status == FileScanStatus.Available && !string.IsNullOrEmpty(file.ChecksumSha256)
            ? file.ChecksumSha256
            : null;

    // Pide el file a CloudStorage. Si está Available, upserta la proyección local y devuelve
    // el checksum. Si CloudStorage no responde o el file no está Available, devuelve null —
    // el consumer de FileAvailable lo adjuntará cuando el bus entregue.
    private static async Task<string?> ResyncFromCloudStorageAsync(
        Guid tenantId,
        Guid fileId,
        IFileMetadataRefRepository fileRepository,
        ISignatureCloudStorageClient storage,
        ILogger logger,
        CancellationToken ct
    )
    {
        var lookup = await storage.GetFileAsync(tenantId, fileId, ct);
        if (lookup.IsFailure)
        {
            logger.LogInformation(
                "Hash lookup for {FileId} fell through to bus (CloudStorage: {Error}).",
                fileId,
                lookup.Error.Message
            );
            return null;
        }

        var metadata = lookup.Value;
        if (!string.Equals(metadata.Status, "Available", StringComparison.OrdinalIgnoreCase))
            return null;
        if (string.IsNullOrEmpty(metadata.ChecksumSha256))
            return null;

        await UpsertProjectionAsync(tenantId, fileId, fileRepository, metadata, ct);
        return metadata.ChecksumSha256;
    }

    private static async Task UpsertProjectionAsync(
        Guid tenantId,
        Guid fileId,
        IFileMetadataRefRepository fileRepository,
        SignatureFileMetadata metadata,
        CancellationToken ct
    )
    {
        var existing = await fileRepository.GetByFileIdAsync(tenantId, fileId, ct);
        if (existing is null)
        {
            var projection = FileMetadataRef.ForAvailable(
                tenantId,
                fileId,
                metadata.ObjectKey ?? string.Empty,
                metadata.ContentType ?? string.Empty,
                metadata.SizeBytes,
                metadata.ChecksumSha256!
            );
            await fileRepository.AddAsync(projection, ct);
        }
        else
        {
            existing.ConfirmAvailable(
                metadata.ObjectKey ?? existing.ObjectKey,
                metadata.ContentType ?? existing.ContentType,
                metadata.SizeBytes,
                metadata.ChecksumSha256!
            );
        }
    }

    // ============== Fase 3: persistir ==============

    private static async Task PersistRequestAsync(
        SignatureRequest request,
        ISignatureRequestRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        await repository.AddAsync(request, ct);
        await unitOfWork.SaveChangesAsync(ct);
    }

    // ============== Fase 4: publicar evento ==============

    private static Task PublishCreatedEventAsync(
        SignatureRequest request,
        CreateSignatureRequestCommand cmd,
        ICorrelationContext correlation,
        IMessageBus bus
    ) =>
        bus.PublishAsync(
                new SignatureRequestCreatedIntegrationEvent
                {
                    TenantId = request.TenantId,
                    CorrelationId = correlation.CorrelationId,
                    SignatureRequestId = request.Id,
                    CreatedByUserId = request.CreatedByUserId,
                    Title = request.Title,
                    Category = request.Category.ToString(),
                    OriginalFileIds = request.Documents.Select(document => document.OriginalFileId).ToList(),
                    DocumentCount = request.Documents.Count,
                    TokenExpirationHours = request.TokenExpirationHours,
                    RequiresSequentialSigning = request.RequiresSequentialSigning,
                    SignerCount = request.Signers.Count,
                    ExpiresAtUtc = request.ExpiresAtUtc,
                    CustomerId = request.PrimaryCustomerId,
                }
            )
            .AsTask();
}
