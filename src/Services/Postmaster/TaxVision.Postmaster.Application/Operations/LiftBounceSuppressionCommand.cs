using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using TaxVision.Postmaster.Application.Feedback;
using TaxVision.Postmaster.Application.Platform;
using TaxVision.Postmaster.Application.Suppression;
using Wolverine;

namespace TaxVision.Postmaster.Application.Operations;

/// <summary>
/// V2-F8-L06 (decisión del dueño): el operador quita la supresión por rebote de una oficina, con motivo. Se elige por
/// el id de la lista enmascarada; la auditoría solo lleva la dirección enmascarada.
/// </summary>
public sealed record LiftBounceSuppressionCommand(
    Guid TenantId,
    Guid SuppressionId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public static class LiftBounceSuppressionHandler
{
    public static async Task<Result> Handle(
        LiftBounceSuppressionCommand cmd,
        ISuppressionListRepository repository,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = PlatformReason.Create(cmd.Reason);
        if (reason.IsFailure)
            return Result.Failure(reason.Error);

        var entry = await repository.GetByIdAsync(cmd.TenantId, cmd.SuppressionId, ct);
        if (entry is null)
            return Result.Failure(
                new Error("SuppressionListEntry.NotFound", "The suppression was not found for this office.")
            );

        var liftable = entry.EnsureOperatorCanLift();
        if (liftable.IsFailure)
            return liftable;

        // Se arma antes de tocar la lista; sin la dirección completa ni las notas.
        var audit = PostmasterOperatorAudit.Build(
            cmd.Operator,
            PostmasterOperatorAudit.BounceSuppressionLifted,
            PostmasterOperatorAudit.SuppressionResource,
            EmailAddressMask.Mask(entry.EmailAddress),
            before: new
            {
                reason = entry.Reason.ToString(),
                addedAtUtc = entry.AddedAtUtc,
                automatic = entry.AddedByUserId is null,
            },
            targetTenantId: cmd.TenantId,
            reason: reason.Value.Value
        );
        if (audit.IsFailure)
            return Result.Failure(audit.Error);

        await repository.RemoveAsync(cmd.TenantId, entry.EmailAddress, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await PostmasterOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success();
    }
}
