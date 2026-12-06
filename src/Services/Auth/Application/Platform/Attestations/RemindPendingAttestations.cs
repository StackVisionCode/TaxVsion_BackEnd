using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.Attestations;

public sealed record RemindPendingAttestationsCommand(
    Guid RequestedByUserId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Vuelve a pedir la firma de la versión vigente a quienes faltan, con motivo y auditado.</summary>
public static class RemindPendingAttestationsHandler
{
    public static readonly Error Disabled = new(
        "Attestation.Disabled",
        "Operator notice signatures are turned off on this platform."
    );

    public static async Task<Result> Handle(
        RemindPendingAttestationsCommand command,
        IOperatorNoticeRepository notices,
        IOptions<PlatformAttestationOptions> options,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (!options.Value.Enabled)
            return Result.Failure(Disabled);
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);
        var current = await notices.GetCurrentAsync(ct);
        if (current is null)
            return Result.Failure(OperatorNoticeErrors.NoneCurrent);

        var record = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                OperatorAttestationAudit.Reminded,
                OperatorAttestationAudit.NoticeResource,
                current.Id.ToString()
            )
            {
                Reason = reason.Value.Value,
                After = new { version = current.Version, contentHash = current.ContentHash },
            }
        );
        if (record.IsFailure)
            return Result.Failure(record.Error);

        // Nada que guardar: el registro y el pedido salen por el outbox del handler.
        await AuthOperatorAudit.PublishAsync(bus, record.Value);
        await bus.PublishAsync(
            new RequestPendingAttestationsCommand(
                current.Id,
                Guid.NewGuid(),
                command.Operator?.CorrelationId ?? Guid.NewGuid().ToString("N")
            )
        );
        return Result.Success();
    }
}
