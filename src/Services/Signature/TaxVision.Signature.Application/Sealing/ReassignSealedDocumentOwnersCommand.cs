using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Admin;
using TaxVision.Signature.Application.Platform;
using Wolverine;

namespace TaxVision.Signature.Application.Sealing;

/// <summary>Resultado de la re-asignacion: cuantas solicitudes se miraron y cuantos archivos se re-asignaron.</summary>
public sealed record ReassignedSealedOwnersReport(bool DryRun, int RequestsScanned, int FilesReassigned);

/// <summary>
/// Migracion (una sola vez): re-asigna en CloudStorage el dueno de los documentos firmados
/// EXISTENTES de un tenant, del OwnerType=Signature (como se guardaban antes del fix) al cliente
/// firmante, para que aparezcan bajo su carpeta "Signed Documents" en Documents. Solo re-asigna
/// cuando hay un unico cliente mapeado (misma regla que los sellados nuevos, ver
/// <see cref="SealedDocumentOwner"/>). Con <paramref name="DryRun"/> solo cuenta, sin publicar.
/// </summary>
public sealed record ReassignSealedDocumentOwnersCommand(
    Guid TenantId,
    bool DryRun,
    string Reason,
    PlatformOperatorStamp? Operator = null
);

public static class ReassignSealedDocumentOwnersHandler
{
    // Reparación hecha o simulada: queda en la auditoría de plataforma con motivo, oficina y conteos.
    public static async Task<Result<ReassignedSealedOwnersReport>> Handle(
        ReassignSealedDocumentOwnersCommand command,
        ISignatureRequestRepository requests,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<ReassignSealedDocumentOwnersCommand> logger,
        CancellationToken ct
    )
    {
        var result = await RunAsync(command, requests, bus, correlation, logger, ct);
        if (result.IsSuccess)
            await SignatureOperatorAudit.RecordRepairAsync(
                bus,
                command.Operator,
                SignatureOperatorAudit.SealedOwnersReassigned,
                SignatureOperatorAudit.RepairResource,
                command.TenantId.ToString(),
                command.TenantId,
                command.Reason,
                new
                {
                    result.Value.DryRun,
                    result.Value.RequestsScanned,
                    result.Value.FilesReassigned,
                },
                logger
            );
        return result;
    }

    private static async Task<Result<ReassignedSealedOwnersReport>> RunAsync(
        ReassignSealedDocumentOwnersCommand command,
        ISignatureRequestRepository requests,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<ReassignSealedDocumentOwnersCommand> logger,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar datos.
        if (RepairReason.Validate(command.TenantId, tenantRequired: true, command.Reason) is { } invalid)
            return Result.Failure<ReassignedSealedOwnersReport>(invalid);
        logger.LogInformation(
            "Sealed owner reassignment for tenant {TenantId} (dryRun {DryRun}). Reason: {Reason}",
            command.TenantId,
            command.DryRun,
            command.Reason.Trim()
        );
        var completed = await requests.ListCompletedWithSealedFileAsync(command.TenantId, ct);
        var reassigned = 0;

        foreach (var request in completed)
        {
            var (ownerType, ownerId) = SealedDocumentOwner.Resolve(
                request.Signers.Select(signer => signer.MappedCustomerId).ToList(),
                request.Id
            );

            // Solo re-asignamos cuando el sellado pertenece claramente a un cliente. Con 0/varios

            // firmantes-cliente se deja como esta (OwnerType=Signature).

            if (ownerType != "Customer")
                continue;

            var fileIds = request
                .Documents.Where(document => document.SealedFileId.HasValue)
                .Select(document => document.SealedFileId)
                .Append(request.CertificateFileId)
                .Concat(request.Documents.Select(document => document.CertificateFileId));

            foreach (var fileId in fileIds)
            {
                if (fileId is not { } id)
                    continue;

                if (!command.DryRun)
                {
                    await bus.PublishAsync(
                        new ReassignFileOwnerRequestedIntegrationEvent
                        {
                            TenantId = command.TenantId,

                            FileId = id,

                            NewOwnerType = ownerType,

                            NewOwnerId = ownerId,

                            ActorId = request.CreatedByUserId,

                            CorrelationId = correlation.CorrelationId,
                        }
                    );
                }

                reassigned++;
            }
        }

        return Result.Success(new ReassignedSealedOwnersReport(command.DryRun, completed.Count, reassigned));
    }
}
