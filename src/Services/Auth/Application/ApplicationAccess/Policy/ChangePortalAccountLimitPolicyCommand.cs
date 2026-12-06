using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.ApplicationAccess.PortalAccounts;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Domain.ApplicationAccess;
using Wolverine;

namespace TaxVision.Auth.Application.ApplicationAccess.Policy;

/// <summary>Inv. 08 F4 (D2): PlatformAdmin cambia el modo del cupo de clientes con acceso, con motivo.</summary>
public sealed record ChangePortalAccountLimitPolicyCommand(
    string? Reason,
    Guid ActorUserId,
    ApplicationAccessMode Mode,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Valida, cambia el modo, guarda con su historial y después avisa a Subscription (outbox).</summary>
public static class ChangePortalAccountLimitPolicyHandler
{
    public static async Task<Result<ApplicationAccessPolicyResponse>> Handle(
        ChangePortalAccountLimitPolicyCommand command,
        IPlatformApplicationAccessPolicyRepository policies,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar la política: Wolverine guarda el DbContext aunque el handler falle.
        var allowed = PlatformApplicationAccessPolicy.ValidateChange(command.Reason, command.ActorUserId);
        if (allowed.IsFailure)
            return Result.Failure<ApplicationAccessPolicyResponse>(allowed.Error);

        var now = DateTime.UtcNow;
        var stored = await policies.GetAsync(ct);
        var policy = stored ?? PlatformApplicationAccessPolicy.CreateDefault(now);
        var before = new { portalAccountLimitMode = policy.PortalAccountLimitMode.ToString() };
        var changed = policy.ChangePortalAccountLimitMode(command.Mode, command.Reason!, command.ActorUserId, now);
        if (changed.IsFailure)
            return Result.Failure<ApplicationAccessPolicyResponse>(changed.Error);

        var audit = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                AuthOperatorAudit.PortalAccountLimitPolicyChanged,
                nameof(PlatformApplicationAccessPolicy),
                "portal-account-limit"
            )
            {
                Reason = AuthOperatorAudit.ReasonOf(command.Reason),
                Before = before,
                After = new { portalAccountLimitMode = policy.PortalAccountLimitMode.ToString() },
            }
        );
        if (audit.IsFailure)
            return Result.Failure<ApplicationAccessPolicyResponse>(audit.Error);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(AuthQuotaModeSource.Announcement(policy.PortalAccountLimitMode, policy.UpdatedAtUtc));
        await AuthOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(ApplicationAccessPolicyResponse.From(policy, stored: true));
    }
}
