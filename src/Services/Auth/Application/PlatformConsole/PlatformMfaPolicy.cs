using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Application.PlatformConsole;

/// <summary>
/// V2-F4-L01: política MFA de la oficina de plataforma. El operador solo cambia los días de dispositivo de
/// confianza; la obligatoriedad no se toca (SEC-14).
/// </summary>
public sealed record PlatformMfaPolicyView(
    bool Required,
    int TrustedDeviceDays,
    int MaxTrustedDeviceDays,
    DateTime? UpdatedAtUtc
)
{
    public static PlatformMfaPolicyView From(TenantMfaPolicy? policy) =>
        new(
            policy?.RequiresFor(UserActorType.PlatformAdmin) ?? true,
            policy?.TrustedDeviceDays ?? TenantMfaPolicy.CreateDefault(PlatformTenant.Id).TrustedDeviceDays,
            TenantMfaPolicy.MaxTrustedDeviceDays,
            policy?.UpdatedAtUtc
        );
}

public sealed record GetPlatformMfaPolicyQuery;

public static class GetPlatformMfaPolicyHandler
{
    public static async Task<Result<PlatformMfaPolicyView>> Handle(
        GetPlatformMfaPolicyQuery query,
        IMfaRepository mfa,
        CancellationToken ct
    ) => Result.Success(PlatformMfaPolicyView.From(await mfa.GetPolicyAsync(PlatformTenant.Id, ct)));
}

public sealed record UpdatePlatformMfaPolicyCommand(
    int TrustedDeviceDays,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public static class UpdatePlatformMfaPolicyHandler
{
    public static async Task<Result<PlatformMfaPolicyView>> Handle(
        UpdatePlatformMfaPolicyCommand command,
        IMfaRepository mfa,
        IAuthAuditWriter audit,
        IRequestContext request,
        ICorrelationContext correlation,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar la política: Wolverine guarda el DbContext aunque el handler falle.
        var reason = PlatformReason.Create(command.Reason);
        if (reason.IsFailure)
            return Result.Failure<PlatformMfaPolicyView>(reason.Error);

        var stored = await mfa.GetPolicyAsync(PlatformTenant.Id, ct);
        var policy = stored ?? TenantMfaPolicy.CreateDefault(PlatformTenant.Id);
        var before = new { trustedDeviceDays = policy.TrustedDeviceDays };
        var changed = policy.Update(
            policy.RequireForEmployees,
            policy.RequireForCustomerPortal,
            command.TrustedDeviceDays
        );
        if (changed.IsFailure)
            return Result.Failure<PlatformMfaPolicyView>(changed.Error);

        var operatorAudit = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                AuthOperatorAudit.PlatformMfaPolicyUpdated,
                nameof(TenantMfaPolicy),
                PlatformTenant.Id.ToString()
            )
            {
                Reason = reason.Value.Value,
                Before = before,
                After = new { trustedDeviceDays = policy.TrustedDeviceDays },
            }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PlatformMfaPolicyView>(operatorAudit.Error);

        if (stored is null)
            await mfa.AddPolicyAsync(policy, ct);
        await audit.AddAsync(
            AuthAuditLog.Record(
                PlatformTenant.Id,
                command.ActorUserId,
                AuthAuditAction.MfaPolicyUpdated,
                true,
                request.IpAddress,
                request.UserAgent,
                correlation.CorrelationId
            ),
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(PlatformMfaPolicyView.From(policy));
    }
}
