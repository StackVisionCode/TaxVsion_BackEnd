using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Signature.Application.Abstractions;
using TaxVision.Signature.Application.Platform;
using Wolverine;

namespace TaxVision.Signature.Application.Admin;

/// <summary>
/// La consola reintenta el sellado de una solicitud con <c>SealingFailedAtUtc</c>: limpia la marca y vuelve a pedir el
/// sellado de lo pendiente. Solo si el sellado falló; lo ya sellado se salta, así que repetirlo no duplica nada.
/// </summary>
public sealed record RetryFailedSealingCommand(
    Guid TenantId,
    Guid SignatureRequestId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public static class RetryFailedSealingHandler
{
    public static readonly Error NotFound = new("Signature.Request.NotFound", "The signature request does not exist.");

    public static readonly Error NotFailed = new(
        "Signature.Sealing.NotFailed",
        "Only a request whose sealing failed can be retried."
    );

    public static async Task<Result<ResealReport>> Handle(
        RetryFailedSealingCommand command,
        ISignatureRequestRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<RetryFailedSealingCommand> logger,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar datos; el motivo con el error común de plataforma.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<ResealReport>(reason.Error);
        if (RepairReason.Validate(command.TenantId, tenantRequired: true, reason.Value.Value) is { } invalid)
            return Result.Failure<ResealReport>(invalid);
        var request = await repository.GetByIdAsync(command.TenantId, command.SignatureRequestId, ct);
        if (request is null)
            return Result.Failure<ResealReport>(NotFound);
        if (request.SealingFailedAtUtc is not { } failedAtUtc)
            return Result.Failure<ResealReport>(NotFailed);

        // El registro del operador se arma antes de tocar la solicitud y sale después de guardar.
        var audit = SignatureOperatorAudit.Build(
            command.Operator,
            SignatureOperatorAudit.SealingRetried,
            SignatureOperatorAudit.RequestResource,
            request.Id.ToString(),
            command.TenantId,
            before: new { sealingFailedAtUtc = failedAtUtc },
            after: new
            {
                sealingFailedAtUtc = (DateTime?)null,
                unsealedDocumentCount = request.Documents.Count(document => document.SealedFileId is null),
            },
            reason: command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<ResealReport>(audit.Error);

        logger.LogInformation(
            "Sealing retry for tenant {TenantId}, request {SignatureRequestId}.",
            command.TenantId,
            command.SignatureRequestId
        );
        var result = await ResealSignatureRequestHandler.ResealAsync(request, unitOfWork, bus, correlation, ct);
        if (result.IsSuccess)
            await SignatureOperatorAudit.PublishAsync(bus, audit.Value);
        return result;
    }
}
