using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Application.ApplicationAccess.Policy;

/// <summary>PlatformAdmin cambia el modo del acceso por aplicación con un motivo.</summary>
public sealed record ChangeApplicationAccessPolicyCommand(string? Reason, Guid ActorUserId, ApplicationAccessMode Mode);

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
        var changed = ApplyMode(policy, command, now);
        if (changed.IsFailure)
            return Result.Failure<ApplicationAccessPolicyResponse>(changed.Error);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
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
