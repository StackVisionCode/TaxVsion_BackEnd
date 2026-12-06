using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform;
using TaxVision.Auth.Domain.ApplicationAccess;
using Wolverine;

namespace TaxVision.Auth.Application.ApplicationAccess.Policy;

/// <summary>PlatformAdmin cambia el modo del acceso por aplicación con un motivo.</summary>
public sealed record ChangeApplicationAccessPolicyCommand(
    string? Reason,
    Guid ActorUserId,
    ApplicationAccessMode Mode,
    PlatformOperatorStamp? Operator = null
);

/// <summary>
/// Valida, aplica el modo con su método, guarda la fila y su historial. El evento de dominio sale al confirmar
/// (Wolverine) y descarta la caché del modo en esta réplica; las demás lo toman al vencer la caché.
/// </summary>
public static class ChangeApplicationAccessPolicyHandler
{
    public static async Task<Result<ApplicationAccessPolicyResponse>> Handle(
        ChangeApplicationAccessPolicyCommand command,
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
        var before = new { mode = policy.Mode.ToString() };
        var changed = ApplyMode(policy, command, now);
        if (changed.IsFailure)
            return Result.Failure<ApplicationAccessPolicyResponse>(changed.Error);

        var audit = AuthOperatorAudit.Build(
            command.Operator,
            new PlatformOperatorAction(
                AuthOperatorAudit.ApplicationAccessPolicyChanged,
                nameof(PlatformApplicationAccessPolicy),
                "application-access"
            )
            {
                Reason = AuthOperatorAudit.ReasonOf(command.Reason),
                Before = before,
                After = new { mode = policy.Mode.ToString() },
            }
        );
        if (audit.IsFailure)
            return Result.Failure<ApplicationAccessPolicyResponse>(audit.Error);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await AuthOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(ApplicationAccessPolicyResponse.From(policy, stored: true));
    }

    // Cada modo por su método con nombre.
    private static Result ApplyMode(
        PlatformApplicationAccessPolicy policy,
        ChangeApplicationAccessPolicyCommand c,
        DateTime now
    ) =>
        c.Mode switch
        {
            ApplicationAccessMode.Enforce => policy.StartEnforcing(c.Reason!, c.ActorUserId, now),
            ApplicationAccessMode.Measure => policy.StartMeasuring(c.Reason!, c.ActorUserId, now),
            _ => policy.TurnOff(c.Reason!, c.ActorUserId, now),
        };
}
