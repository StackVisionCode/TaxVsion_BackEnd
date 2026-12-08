using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Messaging;
using TaxVision.Signature.Application.StorageSpace;
using TaxVision.Signature.Domain.Requests;
using Wolverine;

namespace TaxVision.Signature.Application.Requests.Public;

public static class RejectSignatureHandler
{
    public static async Task<Result> Handle(
        RejectSignatureCommand cmd,
        ISigningTokenService tokenService,
        ISignatureRequestRepository repository,
        IJtiDenylist denylist,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ISignatureRequestListCacheInvalidator listCache,
        CancellationToken ct
    )
    {
        var resolution = await PublicTokenResolver.ResolveAsync(cmd.Token, tokenService, repository, denylist, ct);
        if (resolution.IsFailure)
            return Result.Failure(resolution.Error);

        var (request, signer) = (resolution.Value.Request, resolution.Value.Signer);
        var rejectedAt = DateTime.UtcNow;
        var pendingSigners = CollectPendingSignersExcluding(request, signer.Id);

        var rejection = request.MarkSignerRejected(signer.Id, rejectedAt, cmd.Reason, cmd.ClientIp, cmd.UserAgent);
        if (rejection.IsFailure)
            return rejection;

        await unitOfWork.SaveChangesAsync(ct);
        await listCache.InvalidateAsync(request.TenantId, ct);
        await PublishRejectedAsync(request, signer, rejectedAt, cmd.Reason, pendingSigners, correlation, bus);
        await bus.PublishAsync(SignatureStorageReservation.Released(request, correlation.CorrelationId));
        return Result.Success();
    }

    // Solo los que ya recibieron su enlace: con orden, los siguientes no saben de la solicitud.
    private static IReadOnlyList<Signer> CollectPendingSignersExcluding(SignatureRequest request, Guid excluded) =>
        request.InvitedPendingSigners().Where(s => s.Id != excluded).ToList();

    private static Task PublishRejectedAsync(
        SignatureRequest request,
        Signer signer,
        DateTime rejectedAtUtc,
        string? reason,
        IReadOnlyList<Signer> pendingSigners,
        ICorrelationContext correlation,
        IMessageBus bus
    ) =>
        bus.PublishAsync(
                new SignerRejectedIntegrationEvent
                {
                    TenantId = request.TenantId,
                    CorrelationId = correlation.CorrelationId,
                    SignatureRequestId = request.Id,
                    CreatedByUserId = request.CreatedByUserId,
                    SignerId = signer.Id,
                    RejectedAtUtc = rejectedAtUtc,
                    RevocationEpoch = request.RevocationEpoch,
                    Reason = reason,
                    PendingSignerIds = pendingSigners.Select(s => s.Id).ToList(),
                    PendingSigners = pendingSigners
                        .Select(s => new SignerContactSnapshot(
                            s.Id,
                            s.Email.Value,
                            s.FullName.Value,
                            s.Language,
                            s.Order,
                            s.MappedCustomerId,
                            s.PhoneNumber?.Value,
                            SignerChannelResolver.PreferredChannelFor(s)
                        ))
                        .ToList(),
                    ExternalReference = request.ExternalReference.ToMessaging(),
                }
            )
            .AsTask();
}
