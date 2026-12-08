using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Messaging;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Application.StorageSpace;
using TaxVision.Signature.Domain.Requests;
using Wolverine;

namespace TaxVision.Signature.Application.Requests.Commands.Cancel;

/// <summary>
/// Cancela la solicitud. Una programada que todavía no salió devuelve su unidad de <c>signature.requests_per_period</c>;
/// una ya enviada no (la unidad se consumió al enviar).
/// </summary>
public static class CancelSignatureRequestHandler
{
    public static async Task<Result> Handle(
        CancelSignatureRequestCommand cmd,
        ISignatureRequestRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        SignatureRequestQuota quota,
        CancellationToken ct
    )
    {
        var request = await repository.GetByIdAsync(cmd.TenantId, cmd.SignatureRequestId, ct);
        if (request is null)
            return NotFound();

        var pendingSignerIds = CollectPendingSignerIds(request);
        var scheduledAt = request.Status == SignatureRequestStatus.Scheduled ? request.ScheduledSendAtUtc : null;
        var canceledAt = DateTime.UtcNow;
        var transition = request.Cancel(canceledAt);
        if (transition.IsFailure)
            return transition;

        var usage = scheduledAt is null
            ? SignatureQuotaMessages.Empty
            : await quota.ReleaseScheduleAsync(request.TenantId, request.Id, scheduledAt, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await PublishCanceledEventAsync(request, cmd, canceledAt, pendingSignerIds, correlation, bus);
        await bus.PublishAsync(SignatureStorageReservation.Released(request, correlation.CorrelationId));
        await usage.PublishAsync(bus);
        return Result.Success();
    }

    private static Result NotFound() =>
        Result.Failure(
            new Error("Signature.Request.NotFound", "The signature request does not exist for this tenant.")
        );

    // Solo los que ya recibieron su enlace.
    private static IReadOnlyList<Guid> CollectPendingSignerIds(SignatureRequest request) =>
        request.InvitedPendingSigners().Select(s => s.Id).ToList();

    private static Task PublishCanceledEventAsync(
        SignatureRequest request,
        CancelSignatureRequestCommand cmd,
        DateTime canceledAtUtc,
        IReadOnlyList<Guid> pendingSignerIds,
        ICorrelationContext correlation,
        IMessageBus bus
    ) =>
        bus.PublishAsync(
                new SignatureRequestCanceledIntegrationEvent
                {
                    TenantId = request.TenantId,
                    CorrelationId = correlation.CorrelationId,
                    SignatureRequestId = request.Id,
                    CreatedByUserId = request.CreatedByUserId,
                    CanceledByUserId = cmd.CanceledByUserId,
                    CanceledByUserDisplayName = cmd.CanceledByUserDisplayName,
                    CanceledAtUtc = canceledAtUtc,
                    Reason = cmd.Reason,
                    PendingSignerIds = pendingSignerIds,
                    ExternalReference = request.ExternalReference.ToMessaging(),
                    CustomerId = request.PrimaryCustomerId,
                }
            )
            .AsTask();
}
