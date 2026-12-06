using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Tenant.Domain.Purge;

namespace TaxVision.Tenant.Application.Purge;

/// <summary>
/// V2-F5-L10: registra el acuse de un servicio en su corrida de purga. Idempotente por servicio y sin orden asumido.
/// Corrida inexistente, servicio no esperado o una excepción legal que no le corresponde: se loguea; el acuse válido
/// se guarda igual.
/// </summary>
public static class TenantPurgeStepCompletedConsumer
{
    public static async Task Handle(
        TenantPurgeStepCompletedIntegrationEvent evt,
        ITenantPurgeRunRepository runs,
        IUnitOfWork unitOfWork,
        ILogger<TenantPurgeRun> logger,
        CancellationToken ct
    )
    {
        var run = await runs.GetByIdAsync(evt.PurgeRunId, ct);
        if (run is null || run.TenantId != evt.PurgedTenantId)
        {
            logger.LogWarning(
                "Purge acknowledgement from {Service} for run {RunId} has no matching run; ignored.",
                evt.Service,
                evt.PurgeRunId
            );
            return;
        }

        var allowed = TenantPurgeLegalExceptions.CodesFor(evt.Service);
        var unexpected = evt.RetainedLegalExceptions.Where(code => !allowed.Contains(code)).ToArray();
        if (unexpected.Length > 0)
            logger.LogWarning(
                "Purge acknowledgement from {Service} for tenant {TenantId} retained unknown legal exceptions {Codes}.",
                evt.Service,
                evt.PurgedTenantId,
                string.Join(",", unexpected)
            );

        var completedAt = evt.CompletedAtUtc == default ? DateTime.UtcNow : evt.CompletedAtUtc;
        var result = run.CompleteStep(
            evt.Service,
            completedAt,
            evt.DeletedRecords,
            evt.DeletedFiles,
            evt.RetainedLegalExceptions
        );
        if (result.IsFailure)
        {
            logger.LogWarning(
                "Purge acknowledgement from {Service} for tenant {TenantId} rejected: {Reason}",
                evt.Service,
                evt.PurgedTenantId,
                result.Error.Message
            );
            return;
        }

        if (!result.Value)
            return;

        await unitOfWork.SaveChangesAsync(ct);
        if (run.AllCompleted)
            logger.LogInformation(
                "Purge of tenant {TenantId} completed: every participant acknowledged.",
                evt.PurgedTenantId
            );
    }
}
