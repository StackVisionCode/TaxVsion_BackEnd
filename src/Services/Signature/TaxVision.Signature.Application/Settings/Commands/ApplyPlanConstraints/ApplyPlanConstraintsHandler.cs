using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Platform;
using TaxVision.Signature.Domain.Settings;
using Wolverine;

namespace TaxVision.Signature.Application.Settings.Commands.ApplyPlanConstraints;

public static class ApplyPlanConstraintsHandler
{
    public static async Task<Result> Handle(
        ApplyPlanConstraintsCommand cmd,
        ITenantSignatureSettingsRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var commercial = CommercialKeysIn(cmd);
        if (commercial.Count > 0)
            return Result.Failure(CommercialKeyNotAllowed(commercial));

        var settings = await repository.GetByTenantIdAsync(cmd.TenantId, ct);
        if (settings is null)
            return Result.Failure(new Error("Signature.Settings.NotFound", "No settings found for this tenant."));

        var constraintsResult = SignaturePlanConstraints.Create(
            cmd.MaxDocumentsPerRequest,
            cmd.MaxSignersPerRequest,
            cmd.MaxAllowedPdfBytes,
            cmd.MaxAllowedPages,
            cmd.MinRetentionYears,
            cmd.PurgeAllowed,
            cmd.AllowedChannels,
            cmd.MaxTokenExpirationHours
        );

        if (constraintsResult.IsFailure)
            return Result.Failure(constraintsResult.Error);

        var audit = SignatureOperatorAudit.Build(
            cmd.Operator,
            SignatureOperatorAudit.PlanConstraintsApplied,
            SignatureOperatorAudit.SettingsResource,
            cmd.TenantId.ToString(),
            cmd.TenantId,
            after: AuditSummary(cmd)
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);

        // Lo que eligió la oficina no se reescribe: se acota a los techos nuevos al leerlo.
        settings.ApplyPlanConstraints(constraintsResult.Value);

        await unitOfWork.SaveChangesAsync(ct);

        await bus.PublishAsync(
            new SignaturePlanConstraintsUpdatedIntegrationEvent
            {
                TenantId = cmd.TenantId,
                CorrelationId = correlation.CorrelationId,
                ChangedByUserId = cmd.ChangedByUserId,
                UpdatedAtUtc = settings.UpdatedAtUtc,
            }
        );
        await SignatureOperatorAudit.PublishAsync(bus, audit.Value);

        return Result.Success();
    }

    // DV2-15: todos estos techos son claves del catálogo de entitlements; su excepción por oficina vive solo en
    // Subscription. Aquí solo se puede quitar la excepción vieja (null).
    private static List<string> CommercialKeysIn(ApplyPlanConstraintsCommand cmd)
    {
        var keys = new List<string>();
        if (cmd.MaxDocumentsPerRequest is not null)
            keys.Add("signature.max_documents_per_request");
        if (cmd.MaxSignersPerRequest is not null)
            keys.Add("signature.max_signers_per_request");
        if (cmd.MaxAllowedPdfBytes is not null)
            keys.Add("signature.max_pdf_bytes");
        if (cmd.MaxAllowedPages is not null)
            keys.Add("signature.max_pages_per_document");
        if (cmd.MinRetentionYears is not null)
            keys.Add("signature.min_retention_years");
        if (cmd.PurgeAllowed is not null)
            keys.Add("signature.purge_allowed");
        if (cmd.AllowedChannels is not null)
            keys.Add("signature.channels");
        if (cmd.MaxTokenExpirationHours is not null)
            keys.Add("signature.max_token_hours");
        return keys;
    }

    private static Error CommercialKeyNotAllowed(IReadOnlyList<string> keys) =>
        new Error(
            "Constraints.CommercialKeyNotAllowed",
            $"These limits are sold through the subscription; set an office exception there: {string.Join(", ", keys)}."
        ).WithParams(("keys", string.Join(",", keys)));

    // Los techos enviados; el de horas del enlace sin "token" en la clave (la auditoría rechaza esas claves).
    private static object AuditSummary(ApplyPlanConstraintsCommand cmd) =>
        new
        {
            cmd.MaxDocumentsPerRequest,
            cmd.MaxSignersPerRequest,
            cmd.MaxAllowedPdfBytes,
            cmd.MaxAllowedPages,
            cmd.MinRetentionYears,
            cmd.PurgeAllowed,
            AllowedChannels = cmd.AllowedChannels?.ToString(),
            MaxLinkExpirationHours = cmd.MaxTokenExpirationHours,
        };
}
