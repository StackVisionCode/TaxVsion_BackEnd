using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Application.StorageSpace;
using Wolverine;

namespace TaxVision.Signature.Application.Requests.Commands.CancelSchedule;

/// <summary>
/// F3 — Scheduled → Draft. Idempotente desde Draft falla con <c>NotScheduled</c>. Devuelve la unidad de
/// <c>signature.requests_per_period</c> que reservó el programado.
/// </summary>
public static class CancelScheduleHandler
{
    public static async Task<Result> Handle(
        CancelScheduleCommand cmd,
        ISignatureRequestRepository repository,
        IUnitOfWork unitOfWork,
        ISignatureRequestListCacheInvalidator listCache,
        SignatureRequestQuota quota,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var request = await repository.GetByIdAsync(cmd.TenantId, cmd.SignatureRequestId, ct);
        if (request is null)
            return NotFound();

        var scheduledAt = request.ScheduledSendAtUtc;
        var canceled = request.CancelSchedule();
        if (canceled.IsFailure)
            return canceled;

        var usage = await quota.ReleaseScheduleAsync(request.TenantId, request.Id, scheduledAt, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await listCache.InvalidateAsync(cmd.TenantId, ct);
        await bus.PublishAsync(SignatureStorageReservation.Released(request, correlation.CorrelationId));
        await usage.PublishAsync(bus);
        return Result.Success();
    }

    private static Result NotFound() =>
        Result.Failure(
            new Error("Signature.Request.NotFound", "The signature request does not exist for this tenant.")
        );
}
