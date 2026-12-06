using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Signature.Application.Platform;
using TaxVision.Signature.Domain.Quota;
using Wolverine;

namespace TaxVision.Signature.Application.Quota.Policy;

/// <summary>PlatformAdmin cambia el modo de la cuota de firmas con un motivo.</summary>
public sealed record ChangeSignatureQuotaPolicyCommand(
    string? Reason,
    Guid ActorUserId,
    SignatureQuotaMode Mode,
    PlatformOperatorStamp? Operator = null
);

public static class ChangeSignatureQuotaPolicyHandler
{
    public static async Task<Result<SignatureQuotaPolicyResponse>> Handle(
        ChangeSignatureQuotaPolicyCommand command,
        ISignatureQuotaPolicyRepository policies,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar la política: Wolverine guarda el DbContext aunque el handler falle.
        var allowed = SignatureQuotaPolicy.ValidateChange(command.Reason, command.ActorUserId);
        if (allowed.IsFailure)
            return Result.Failure<SignatureQuotaPolicyResponse>(allowed.Error);
        var audit = SignatureOperatorAudit.Build(
            command.Operator,
            SignatureOperatorAudit.QuotaPolicyChanged,
            SignatureOperatorAudit.QuotaPolicyResource,
            SignatureQuotaPolicy.GlobalId.ToString(),
            after: new { Mode = command.Mode.ToString() },
            reason: command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<SignatureQuotaPolicyResponse>(audit.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await policies.GetAsync(ct);
        var policy = stored ?? SignatureQuotaPolicy.CreateDefault(now);
        var changed = ApplyMode(policy, command, now);
        if (changed.IsFailure)
            return Result.Failure<SignatureQuotaPolicyResponse>(changed.Error);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await PublishEventsAsync(policy, bus);
        await SignatureOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(SignatureQuotaPolicyResponse.From(policy, stored: true));
    }

    // Cada modo por su método con nombre.
    private static Result ApplyMode(SignatureQuotaPolicy policy, ChangeSignatureQuotaPolicyCommand c, DateTime now) =>
        c.Mode switch
        {
            SignatureQuotaMode.Enforce => policy.StartEnforcing(c.Reason!, c.ActorUserId, now),
            SignatureQuotaMode.Measure => policy.BackToMeasuring(c.Reason!, c.ActorUserId, now),
            _ => policy.TurnOff(c.Reason!, c.ActorUserId, now),
        };

    // Signature no despacha eventos de dominio desde EF: salen por el outbox de esta transacción. Inv. 08 F3: el
    // modo nuevo también va a Subscription, que no publica add-ons de una cuota sin hacer cumplir.
    private static async Task PublishEventsAsync(SignatureQuotaPolicy policy, IMessageBus bus)
    {
        foreach (var domainEvent in policy.DomainEvents)
            await bus.PublishAsync((SignatureQuotaPolicyChangedDomainEvent)domainEvent);
        policy.ClearDomainEvents();
        await bus.PublishAsync(SignatureQuotaModeSource.Announcement(policy.Mode, policy.UpdatedAtUtc));
    }
}
