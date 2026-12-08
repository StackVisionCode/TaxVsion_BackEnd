using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Admin;
using Wolverine;

namespace TaxVision.Signature.Application.Requests.Commands.RetrySealing;

/// <summary>La oficina pide sellar otra vez una solicitud cuyo sellado falló.</summary>
public sealed record RetrySealingCommand(Guid TenantId, Guid SignatureRequestId);

public static class RetrySealingHandler
{
    public static async Task<Result> Handle(
        RetrySealingCommand command,
        ISignatureRequestRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var request = await repository.GetByIdAsync(command.TenantId, command.SignatureRequestId, ct);
        if (request is null)
            return Result.Failure(RetryFailedSealingHandler.NotFound);
        if (request.SealingFailedAtUtc is null)
            return Result.Failure(RetryFailedSealingHandler.NotFailed);

        var resealed = await ResealSignatureRequestHandler.ResealAsync(request, unitOfWork, bus, correlation, ct);
        return resealed.IsSuccess ? Result.Success() : Result.Failure(resealed.Error);
    }
}
