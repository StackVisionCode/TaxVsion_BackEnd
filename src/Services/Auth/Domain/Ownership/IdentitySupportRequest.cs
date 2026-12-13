using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Domain.Ownership;

public enum IdentitySupportRequestKind
{
    /// <summary>Quitar la verificación en dos pasos (D-31, procedimiento §2).</summary>
    MfaReset = 1,

    /// <summary>Cambiar el dueño de una oficina cuyo dueño ya no está (D-32 paso 3, procedimiento §3).</summary>
    OwnerChange = 2,
}

/// <summary>Pending → Applied | Cancelled | Rejected (este último solo lo hace el dueño actual).</summary>
public enum IdentitySupportRequestStatus
{
    Pending,
    Applied,
    Cancelled,
    Rejected,
}

/// <summary>
/// Pedido de soporte de identidad de TaxOffix. Un operador lo registra con el ticket y el motivo; queda pendiente durante
/// la espera y lo aplica otro operador. Es de la oficina de plataforma (como las concesiones de emergencia); la oficina
/// afectada va en <see cref="TargetTenantId"/>. No se borra.
/// </summary>
public sealed class IdentitySupportRequest : AggregateRoot
{
    public const int MaxTicketLength = 100;

    private IdentitySupportRequest() { }

    public IdentitySupportRequestKind Kind { get; private set; }
    public Guid TargetTenantId { get; private set; }

    /// <summary>MFA: la cuenta afectada. Dueño: el dueño actual.</summary>
    [UserReference(UserReferenceKind.Provenance, Note = "Cuenta afectada por el pedido de soporte; evidencia.")]
    public Guid TargetUserId { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Administrador que pasa a ser dueño; evidencia.")]
    public Guid? NewOwnerUserId { get; private set; }

    public string TicketNumber { get; private set; } = default!;
    public string Reason { get; private set; } = default!;

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que registró el pedido; evidencia.")]
    public Guid RequestedByUserId { get; private set; }

    public DateTime RequestedAtUtc { get; private set; }

    /// <summary>Desde cuándo se puede aplicar (fin de la espera).</summary>
    public DateTime EligibleAtUtc { get; private set; }

    public IdentitySupportRequestStatus Status { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Operador que aplicó o canceló, o dueño que rechazó; evidencia."
    )]
    public Guid? ClosedByUserId { get; private set; }

    public string? CloseReason { get; private set; }

    public bool IsPending => Status == IdentitySupportRequestStatus.Pending;

    /// <summary>
    /// Dueño de una oficina, u operador de TaxOffix. A los demás los atiende el dueño desde Team; al dueño nadie de
    /// su oficina puede restablecerlo, así que siempre puede pedir ayuda aunque haya otro administrador.
    /// </summary>
    public static Result CheckMfaResetTarget(Guid operatorUserId, User target)
    {
        if (target.Id == operatorUserId)
            return Result.Failure(IdentitySupportErrors.SelfTarget);
        if (!target.IsActive)
            return Result.Failure(IdentitySupportErrors.TargetNotAllowed);
        return target.ActorType switch
        {
            UserActorType.PlatformAdmin when target.TenantId == PlatformTenant.Id => Result.Success(),
            UserActorType.TenantAdmin when target.IsOwner => Result.Success(),
            UserActorType.TenantAdmin or UserActorType.TenantEmployee => Result.Failure(
                IdentitySupportErrors.OfficeHandles
            ),
            _ => Result.Failure(IdentitySupportErrors.TargetNotAllowed),
        };
    }

    /// <summary>El dueño actual y un administrador activo de la misma oficina con MFA.</summary>
    public static Result CheckOwnerChange(User currentOwner, User newOwner)
    {
        if (!currentOwner.IsOwner)
            return Result.Failure(OwnershipErrors.NotOwner);
        if (!OwnershipTransfer.IsOtherActiveAdmin(currentOwner, newOwner))
            return Result.Failure(OwnershipErrors.TargetNotAdmin);
        return newOwner.MfaEnabled ? Result.Success() : Result.Failure(IdentitySupportErrors.NewOwnerMfaRequired);
    }

    public static Result<IdentitySupportRequest> ForMfaReset(
        Guid operatorUserId,
        User target,
        string? ticket,
        string? reason,
        DateTime now,
        TimeSpan wait
    )
    {
        var allowed = CheckMfaResetTarget(operatorUserId, target);
        if (allowed.IsFailure)
            return Result.Failure<IdentitySupportRequest>(allowed.Error);
        return Create(IdentitySupportRequestKind.MfaReset, operatorUserId, target, null, ticket, reason, now, wait);
    }

    public static Result<IdentitySupportRequest> ForOwnerChange(
        Guid operatorUserId,
        User currentOwner,
        User newOwner,
        string? ticket,
        string? reason,
        DateTime now,
        TimeSpan wait
    )
    {
        var allowed = CheckOwnerChange(currentOwner, newOwner);
        if (allowed.IsFailure)
            return Result.Failure<IdentitySupportRequest>(allowed.Error);
        return Create(
            IdentitySupportRequestKind.OwnerChange,
            operatorUserId,
            currentOwner,
            newOwner.Id,
            ticket,
            reason,
            now,
            wait
        );
    }

    /// <summary>Otro operador, pasada la espera. Las reglas de las cuentas las vuelve a mirar el caso de uso.</summary>
    public Result Apply(Guid operatorUserId, DateTime now)
    {
        if (!IsPending)
            return Result.Failure(IdentitySupportErrors.NotPending);
        if (operatorUserId == RequestedByUserId)
            return Result.Failure(IdentitySupportErrors.SameOperator);
        if (now < EligibleAtUtc)
            return Result.Failure(IdentitySupportErrors.WaitNotOver);
        return Close(IdentitySupportRequestStatus.Applied, operatorUserId, null, now);
    }

    public Result Cancel(Guid operatorUserId, string? reason, DateTime now)
    {
        if (!IsPending)
            return Result.Failure(IdentitySupportErrors.NotPending);
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure(parsed.Error);
        return Close(IdentitySupportRequestStatus.Cancelled, operatorUserId, parsed.Value.Value, now);
    }

    /// <summary>El dueño actual entra y se opone al cambio de dueño.</summary>
    public Result RejectByOwner(Guid userId, DateTime now)
    {
        if (!IsPending)
            return Result.Failure(IdentitySupportErrors.NotPending);
        if (Kind != IdentitySupportRequestKind.OwnerChange || userId != TargetUserId)
            return Result.Failure(IdentitySupportErrors.NotCurrentOwner);
        return Close(IdentitySupportRequestStatus.Rejected, userId, null, now);
    }

    private static Result<IdentitySupportRequest> Create(
        IdentitySupportRequestKind kind,
        Guid operatorUserId,
        User target,
        Guid? newOwnerUserId,
        string? ticket,
        string? reason,
        DateTime now,
        TimeSpan wait
    )
    {
        var trimmedTicket = ticket?.Trim() ?? string.Empty;
        if (trimmedTicket.Length is 0 or > MaxTicketLength)
            return Result.Failure<IdentitySupportRequest>(IdentitySupportErrors.TicketRequired);
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure<IdentitySupportRequest>(parsed.Error);

        var request = new IdentitySupportRequest
        {
            Kind = kind,
            TargetTenantId = target.TenantId,
            TargetUserId = target.Id,
            NewOwnerUserId = newOwnerUserId,
            TicketNumber = trimmedTicket,
            Reason = parsed.Value.Value,
            RequestedByUserId = operatorUserId,
            RequestedAtUtc = now,
            EligibleAtUtc = now + wait,
            Status = IdentitySupportRequestStatus.Pending,
        };
        request.SetTenant(PlatformTenant.Id);
        return Result.Success(request);
    }

    private Result Close(IdentitySupportRequestStatus status, Guid byUserId, string? reason, DateTime now)
    {
        Status = status;
        ClosedAtUtc = now;
        ClosedByUserId = byUserId;
        CloseReason = reason;
        return Result.Success();
    }
}
