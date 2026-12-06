using System.Net;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using Wolverine;
using Wolverine.Persistence.Durability.DeadLetterManagement;
using Wolverine.Runtime;

namespace BuildingBlocks.Web.Ops;

/// <summary>
/// Reintentar = Wolverine reenvía el mismo mensaje (su consumidor ya es idempotente); descartar = se quita de la cola
/// de errores sin reenviar. Valida el motivo, arma la auditoría del operador antes de actuar y la publica después.
/// </summary>
internal sealed class WolverineDeadLetterOperator(
    IWolverineRuntime runtime,
    IMessageBus bus,
    IOptions<PlatformAuditOptions> audit,
    IOptions<PlatformOpsOptions> options
) : IDeadLetterOperator
{
    public Task<Result<DeadLetterActionResponse>> ReplayAsync(
        Guid id,
        DeadLetterActionRequest request,
        CancellationToken ct = default
    ) => ActAsync(id, request, replay: true, ct);

    public Task<Result<DeadLetterActionResponse>> DiscardAsync(
        Guid id,
        DeadLetterActionRequest request,
        CancellationToken ct = default
    ) => ActAsync(id, request, replay: false, ct);

    private async Task<Result<DeadLetterActionResponse>> ActAsync(
        Guid id,
        DeadLetterActionRequest request,
        bool replay,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(request.Reason);
        if (reason.IsFailure)
            return Result.Failure<DeadLetterActionResponse>(reason.Error);
        if (request.OperatorUserId == Guid.Empty)
            return Result.Failure<DeadLetterActionResponse>(PlatformOpsErrors.OperatorMissing);

        var deadLetters = runtime.Storage.DeadLetters;
        var envelope = await deadLetters.DeadLetterEnvelopeByIdAsync(id, null!);
        if (envelope is null)
            return Result.Failure<DeadLetterActionResponse>(PlatformOpsErrors.DeadLetterNotFound);

        var action = replay ? PlatformOpsRoutes.Replay : PlatformOpsRoutes.Discard;
        var record = PlatformOperatorAudit.BuildFor(
            audit.Value,
            request.OperatorUserId,
            IPAddress.TryParse(request.OperatorIp, out var ip) ? ip : null,
            options.Value.ServiceName,
            new PlatformOperatorAction(
                replay ? PlatformOpsAuditActions.DeadLetterReplay : PlatformOpsAuditActions.DeadLetterDiscard,
                PlatformOpsAuditActions.DeadLetterResource,
                id.ToString()
            )
            {
                Reason = reason.Value.Value,
                Before = new { messageType = envelope.MessageType, exceptionType = envelope.ExceptionType },
                After = new { action },
                CorrelationId = request.CorrelationId ?? string.Empty,
            }
        );
        if (record.IsFailure)
            return Result.Failure<DeadLetterActionResponse>(record.Error);

        var query = new DeadLetterEnvelopeQuery([id]);
        if (replay)
            await deadLetters.ReplayAsync(query, ct);
        else
            await deadLetters.DiscardAsync(query, ct);

        if (record.Value is { } recorded)
            await bus.PublishAsync(recorded);

        return Result.Success(new DeadLetterActionResponse(id, action, envelope.MessageType));
    }
}
