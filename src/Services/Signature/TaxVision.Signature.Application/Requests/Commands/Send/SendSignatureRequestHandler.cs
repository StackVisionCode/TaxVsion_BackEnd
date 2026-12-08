using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Quota;
using TaxVision.Signature.Application.StorageSpace;
using TaxVision.Signature.Domain.Requests;
using Wolverine;

namespace TaxVision.Signature.Application.Requests.Commands.Send;

/// <summary>
/// Transiciona <c>Ready → InProgress</c> y publica el <see cref="SignatureRequestSentIntegrationEvent"/>.
/// Invita solo a los firmantes del turno: con orden, al primero; sin orden, a todos. Consume una unidad de
/// <c>signature.requests_per_period</c> en la misma transacción (un programado confirma la que reservó).
/// </summary>
public static class SendSignatureRequestHandler
{
    public static async Task<Result> Handle(
        SendSignatureRequestCommand cmd,
        ISignatureRequestRepository repository,
        ISigningTokenService tokenService,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ISignatureRequestListCacheInvalidator listCache,
        IOfficeTimeZone zones,
        SignatureRequestQuota quota,
        SignatureStorageReservation storageSpace,
        CancellationToken ct
    )
    {
        var request = await repository.GetByIdAsync(cmd.TenantId, cmd.SignatureRequestId, ct);
        if (request is null)
            return NotFound();

        // La cuota se aparta antes de tocar el agregado: sin unidad no cambia nada.
        var hold = await quota.HoldForSendAsync(request, manual: cmd.SentByUserId is not null, ct);
        if (hold.IsFailure)
            return await RefusedAsync(cmd, request, hold.Error, correlation, bus);

        // Espacio para lo firmado: se comprueba antes de pedirle la firma a nadie.
        var space = await storageSpace.HoldAsync(request, manual: cmd.SentByUserId is not null, ct);
        if (space.IsFailure)
        {
            await quota.ReleaseHoldAsync(hold.Value, ct);
            return space;
        }

        var sentAt = DateTime.UtcNow;
        var transition = await SendAsync(request, sentAt, zones, ct);
        if (transition.IsFailure)
        {
            await quota.ReleaseHoldAsync(hold.Value, ct);
            return transition;
        }

        // Emitir los tokens ANTES de guardar: cada emisión registra el jti actual del firmante en el
        // aggregate (para poder revocar ese enlace en un futuro reenvío), y el save lo persiste.
        var invitations = SignerInvitationIssuer.IssueDue(request, tokenService);
        var usage = await quota.CommitSendAsync(hold.Value, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await listCache.InvalidateAsync(cmd.TenantId, ct);

        await PublishSentEventAsync(request, sentAt, cmd.SentByUserId, correlation, bus);
        await SignerInvitationIssuer.PublishAsync(request, invitations, correlation, bus);
        await bus.PublishAsync(SignatureStorageReservation.Confirmed(request, correlation.CorrelationId));
        await usage.PublishAsync(bus);
        return Result.Success();
    }

    // F5: un formulario sin cuota deja la solicitud sin enviar y avisa a la oficina (nada que guardar).
    private static async Task<Result> RefusedAsync(
        SendSignatureRequestCommand cmd,
        SignatureRequest request,
        Error error,
        ICorrelationContext correlation,
        IMessageBus bus
    )
    {
        var manual = cmd.SentByUserId is not null;
        if (AutoSendBlockedNotice.For(request, manual, error, correlation.CorrelationId) is { } notice)
            await bus.PublishAsync(notice);
        return Result.Failure(error);
    }

    // P8: la zona de la oficina queda congelada en la solicitud para el campo Date y el certificado.
    private static async Task<Result> SendAsync(
        SignatureRequest request,
        DateTime sentAtUtc,
        IOfficeTimeZone zones,
        CancellationToken ct
    )
    {
        var officeZone = await zones.ResolveAsync(request.TenantId, ct);
        return request.Send(sentAtUtc, officeZone.Id);
    }

    // ============== Publicar Sent global ==============

    private static Task PublishSentEventAsync(
        SignatureRequest request,
        DateTime sentAtUtc,
        Guid? sentByUserId,
        ICorrelationContext correlation,
        IMessageBus bus
    ) =>
        bus.PublishAsync(
                new SignatureRequestSentIntegrationEvent
                {
                    TenantId = request.TenantId,
                    CorrelationId = correlation.CorrelationId,
                    SignatureRequestId = request.Id,
                    CreatedByUserId = request.CreatedByUserId,
                    SentAtUtc = sentAtUtc,
                    SignerIds = request.Signers.Select(s => s.Id).ToList(),
                    SentByUserId = sentByUserId,
                    CustomerId = request.PrimaryCustomerId,
                }
            )
            .AsTask();

    private static Result NotFound() =>
        Result.Failure(
            new Error("Signature.Request.NotFound", "The signature request does not exist for this tenant.")
        );
}
