using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Platform;
using TaxVision.Mobile.Domain.Access;
using Wolverine;

namespace TaxVision.Mobile.Application.Access.Policy;

/// <summary>PlatformAdmin cambia el modo del acceso a la app del cliente con un motivo.</summary>
public sealed record ChangeMobileAppAccessPolicyCommand(
    string? Reason,
    Guid ActorUserId,
    MobileAppAccessMode Mode,
    PlatformOperatorStamp? Operator = null
);

public static class ChangeMobileAppAccessPolicyHandler
{
    public static async Task<Result<MobileAppAccessPolicyResponse>> Handle(
        ChangeMobileAppAccessPolicyCommand command,
        IMobileAppAccessPolicyRepository policies,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar la política: Wolverine guarda el DbContext aunque el handler falle.
        var allowed = MobileAppAccessPolicy.ValidateChange(command.Reason, command.ActorUserId);
        if (allowed.IsFailure)
            return Result.Failure<MobileAppAccessPolicyResponse>(allowed.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await policies.GetAsync(ct);
        var policy = stored ?? MobileAppAccessPolicy.CreateDefault(now);
        var before = new { mode = policy.Mode.ToString() };
        var changed = ApplyMode(policy, command, now);
        if (changed.IsFailure)
            return Result.Failure<MobileAppAccessPolicyResponse>(changed.Error);

        // V2-F2-L07: el registro del operador se arma antes de guardar y sale después.
        var audit = MobileOperatorAudit.Build(
            command.Operator,
            MobileOperatorAudit.AccessPolicyChanged,
            MobileOperatorAudit.AccessPolicyResource,
            "mobile-app-access-policy",
            before,
            new { mode = policy.Mode.ToString() },
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<MobileAppAccessPolicyResponse>(audit.Error);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        // El evento de dominio sale por el outbox de esta transacción (UseTaxVisionDomainEvents).
        await unitOfWork.SaveChangesAsync(ct);
        // Guardado el cambio, el modo nuevo va a Subscription por el outbox.
        await bus.PublishAsync(MobileQuotaModeSource.Announcement(policy.Mode, policy.UpdatedAtUtc));
        await MobileOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(MobileAppAccessPolicyResponse.From(policy, stored: true));
    }

    // Cada modo por su método con nombre.
    private static Result ApplyMode(MobileAppAccessPolicy policy, ChangeMobileAppAccessPolicyCommand c, DateTime now) =>
        c.Mode switch
        {
            MobileAppAccessMode.Enforce => policy.StartEnforcing(c.Reason!, c.ActorUserId, now),
            MobileAppAccessMode.Measure => policy.StartMeasuring(c.Reason!, c.ActorUserId, now),
            _ => policy.TurnOff(c.Reason!, c.ActorUserId, now),
        };
}
