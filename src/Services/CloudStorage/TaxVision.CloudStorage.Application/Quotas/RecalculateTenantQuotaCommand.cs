using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Quotas;
using Wolverine;

namespace TaxVision.CloudStorage.Application.Quotas;

/// <summary>
/// CST-5 (reposición): fija Used/Reserved del tenant con la regla de <see cref="FileObject.QuotaFootprint"/> más lo
/// apartado para operaciones en curso.
/// Toma la fila con candado, así que no compite con Reserve/Commit; correrlo dos veces da lo mismo.
/// </summary>
public sealed record RecalculateTenantQuotaCommand(Guid TenantId, Guid ActorId, PlatformOperatorStamp? Operator = null);

public sealed record RecalculateTenantQuotaResponse(
    long UsedBytesBefore,
    long ReservedBytesBefore,
    long UsedBytesAfter,
    long ReservedBytesAfter
);

public static class RecalculateTenantQuotaHandler
{
    public static async Task<Result<RecalculateTenantQuotaResponse>> Handle(
        RecalculateTenantQuotaCommand command,
        IStorageLimitRepository limits,
        IStorageReservationRepository reservations,
        IFileObjectRepository files,
        IStorageAuditRepository audit,
        ISystemClock clock,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var limit = await limits.GetForUpdateAsync(command.TenantId, ct);
        if (limit is null)
            return Result.Failure<RecalculateTenantQuotaResponse>(QuotaErrors.NotProvisioned);

        long used = 0;
        var reserved = await reservations.SumReservedAsync(command.TenantId, ct);
        foreach (var input in await files.ListQuotaInputsAsync(command.TenantId, ct))
        {
            if (input.Footprint == QuotaFootprint.Used)
                used += input.SizeBytes;
            else if (input.Footprint == QuotaFootprint.Reserved)
                reserved += input.SizeBytes;
        }

        var response = new RecalculateTenantQuotaResponse(limit.UsedBytes, limit.ReservedBytes, used, reserved);
        // V2-F2-L08: el registro del operador se arma antes de fijar los contadores.
        var operatorAudit = CloudStorageOperatorAudit.Build(
            command.Operator,
            CloudStorageOperatorAudit.QuotaRecalculated,
            CloudStorageOperatorAudit.QuotaResource,
            command.TenantId.ToString(),
            command.TenantId,
            before: new { usedBytes = response.UsedBytesBefore, reservedBytes = response.ReservedBytesBefore },
            after: new { usedBytes = used, reservedBytes = reserved }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<RecalculateTenantQuotaResponse>(operatorAudit.Error);
        var recalculated = limit.Recalculate(used, reserved);
        if (recalculated.IsFailure)
            return Result.Failure<RecalculateTenantQuotaResponse>(recalculated.Error);

        audit.Add(
            StorageAccessLog.Create(
                command.TenantId,
                null,
                command.ActorId,
                "quota.recalculated",
                "success",
                null,
                null,
                $"quota-recalc-{command.TenantId:N}",
                $"used={response.UsedBytesBefore}->{used};reserved={response.ReservedBytesBefore}->{reserved}",
                clock.UtcNow
            )
        );
        await unitOfWork.SaveChangesAsync(ct);
        await CloudStorageOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(response);
    }
}
