using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Application.StorageSpace;
using Wolverine;

namespace TaxVision.Signature.Application.Requests.Commands.ScheduleSend;

/// <summary>
/// F3 — Transiciona Draft → Scheduled validando las mismas precondiciones que un envío manual
/// (hash + firmantes + ≥1 campo). La UI valida la zona horaria antes de llamar; aquí comparamos
/// contra <c>DateTime.UtcNow</c> para rechazar programaciones en el pasado. Reserva una unidad de
/// <c>signature.requests_per_period</c> en el período de la fecha programada.
/// </summary>
public static class ScheduleSendHandler
{
    public static async Task<Result> Handle(
        ScheduleSendCommand cmd,
        ISignatureRequestRepository repository,
        IUnitOfWork unitOfWork,
        ISignatureRequestListCacheInvalidator listCache,
        SignatureRequestQuota quota,
        SignatureStorageReservation storageSpace,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var request = await repository.GetByIdAsync(cmd.TenantId, cmd.SignatureRequestId, ct);
        if (request is null)
            return NotFound();

        // La cuota se aparta antes de tocar el agregado: sin unidad la solicitud sigue como estaba.
        var hold = await quota.HoldForScheduleAsync(request, cmd.ScheduledSendAtUtc, ct);
        if (hold.IsFailure)
            return hold;

        var space = await storageSpace.HoldAsync(request, manual: true, ct);
        if (space.IsFailure)
        {
            await quota.UndoScheduleAsync(hold.Value, request, ct);
            return space;
        }

        var scheduled = request.ScheduleSend(cmd.ScheduledSendAtUtc, DateTime.UtcNow);
        if (scheduled.IsFailure)
        {
            await quota.UndoScheduleAsync(hold.Value, request, ct);
            return scheduled;
        }

        var usage = await quota.ScheduledAsync(hold.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await listCache.InvalidateAsync(cmd.TenantId, ct);
        await bus.PublishAsync(SignatureStorageReservation.Confirmed(request, correlation.CorrelationId));
        await usage.PublishAsync(bus);
        return Result.Success();
    }

    private static Result NotFound() =>
        Result.Failure(
            new Error("Signature.Request.NotFound", "The signature request does not exist for this tenant.")
        );
}
