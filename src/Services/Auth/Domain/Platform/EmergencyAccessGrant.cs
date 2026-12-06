using BuildingBlocks.Domain;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>Lo que permite una concesión de emergencia. Nunca un permiso de contenido.</summary>
public enum EmergencyAccessCapability
{
    IncidentContainment = 1,
}

/// <summary>Requested → Active → Expired | Revoked | Released; Requested → Rejected | Expired.</summary>
public enum EmergencyAccessGrantStatus
{
    Requested,
    Active,
    Expired,
    Revoked,
    Rejected,

    /// <summary>La soltó quien la pidió antes de vencer (decisión del dueño).</summary>
    Released,
}

/// <summary>
/// Concesión de emergencia de dos personas (DV2-05): un operador la pide para una oficina y un incidente, otra persona
/// con <c>platform.security.emergency.approve</c> la aprueba y vence sola en 1 a 4 horas. Solo da la capacidad pedida,
/// solo para esa oficina y solo mientras está activa. Es de la oficina de plataforma; no se borra.
/// </summary>
public sealed class EmergencyAccessGrant : AggregateRoot
{
    public const int MinDurationMinutes = 60;
    public const int MaxDurationMinutes = 240;
    public const int MaxTicketLength = 100;

    /// <summary>Una solicitud sin aprobar vence a la hora.</summary>
    public static readonly TimeSpan ApprovalWindow = TimeSpan.FromHours(1);

    private EmergencyAccessGrant() { }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que pidió la concesión; evidencia.")]
    public Guid RequesterUserId { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que aprobó o rechazó; evidencia.")]
    public Guid? ApproverUserId { get; private set; }

    public Guid TargetTenantId { get; private set; }
    public Guid IncidentId { get; private set; }
    public EmergencyAccessCapability Capability { get; private set; }
    public string Reason { get; private set; } = default!;
    public string? TicketId { get; private set; }
    public int RequestedDurationMinutes { get; private set; }
    public EmergencyAccessGrantStatus Status { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public DateTime ApprovalDeadlineUtc { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }
    public string? DecisionReason { get; private set; }
    public DateTime? ActivatedAtUtc { get; private set; }
    public DateTime? ExpiresAtUtc { get; private set; }
    public DateTime? EndedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "PlatformAdmin que revocó o soltó la concesión; evidencia.")]
    public Guid? EndedByUserId { get; private set; }

    public string? EndReason { get; private set; }

    public bool IsOpen => Status is EmergencyAccessGrantStatus.Requested or EmergencyAccessGrantStatus.Active;

    /// <summary>Permisos que da mientras está activa.</summary>
    public IReadOnlyList<string> PermissionCodes => PermissionCatalog.EmergencyGrantCodes(Capability);

    public bool IsActiveAt(DateTime now) => Status == EmergencyAccessGrantStatus.Active && ExpiresAtUtc > now;

    /// <summary>El job la vence: activa pasada su hora o solicitud sin aprobar fuera de plazo.</summary>
    public bool IsDueAt(DateTime now) =>
        Status switch
        {
            EmergencyAccessGrantStatus.Active => ExpiresAtUtc <= now,
            EmergencyAccessGrantStatus.Requested => ApprovalDeadlineUtc <= now,
            _ => false,
        };

    public static Result<EmergencyAccessGrant> Request(
        Guid requesterUserId,
        Guid targetTenantId,
        TenantKind? targetKind,
        Guid incidentId,
        EmergencyAccessCapability capability,
        int durationMinutes,
        string? reason,
        string? ticketId,
        DateTime now
    )
    {
        if (requesterUserId == Guid.Empty)
            return Result.Failure<EmergencyAccessGrant>(EmergencyGrantErrors.ActorRequired);
        if (targetKind is null)
            return Result.Failure<EmergencyAccessGrant>(EmergencyGrantErrors.OfficeNotFound);
        if (targetKind != TenantKind.Customer || targetTenantId == PlatformTenant.Id)
            return Result.Failure<EmergencyAccessGrant>(EmergencyGrantErrors.OfficeNotCustomer);
        if (incidentId == Guid.Empty)
            return Result.Failure<EmergencyAccessGrant>(EmergencyGrantErrors.IncidentNotOpen);
        if (!Enum.IsDefined(capability))
            return Result.Failure<EmergencyAccessGrant>(EmergencyGrantErrors.InvalidCapability);
        if (durationMinutes is < MinDurationMinutes or > MaxDurationMinutes)
            return Result.Failure<EmergencyAccessGrant>(EmergencyGrantErrors.InvalidDuration);
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure<EmergencyAccessGrant>(parsed.Error);
        var ticket = string.IsNullOrWhiteSpace(ticketId) ? null : ticketId.Trim();
        if (ticket?.Length > MaxTicketLength)
            return Result.Failure<EmergencyAccessGrant>(EmergencyGrantErrors.InvalidTicket);

        var grant = new EmergencyAccessGrant
        {
            RequesterUserId = requesterUserId,
            TargetTenantId = targetTenantId,
            IncidentId = incidentId,
            Capability = capability,
            Reason = parsed.Value.Value,
            TicketId = ticket,
            RequestedDurationMinutes = durationMinutes,
            Status = EmergencyAccessGrantStatus.Requested,
            RequestedAtUtc = now,
            ApprovalDeadlineUtc = now.Add(ApprovalWindow),
        };
        grant.SetTenant(PlatformTenant.Id);
        return Result.Success(grant);
    }

    /// <summary>Otra persona con el permiso de aprobar, dentro del plazo. Activa por la duración pedida.</summary>
    public Result Approve(Guid approverUserId, bool approverMayApprove, DateTime now)
    {
        var decided = Decide(approverUserId, approverMayApprove, now);
        if (decided.IsFailure)
            return decided;

        Status = EmergencyAccessGrantStatus.Active;
        ApproverUserId = approverUserId;
        DecidedAtUtc = now;
        ActivatedAtUtc = now;
        ExpiresAtUtc = now.AddMinutes(RequestedDurationMinutes);
        return Result.Success();
    }

    public Result Reject(Guid approverUserId, bool approverMayApprove, string? reason, DateTime now)
    {
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure(parsed.Error);
        var decided = Decide(approverUserId, approverMayApprove, now);
        if (decided.IsFailure)
            return decided;

        Status = EmergencyAccessGrantStatus.Rejected;
        ApproverUserId = approverUserId;
        DecidedAtUtc = now;
        DecisionReason = parsed.Value.Value;
        return Result.Success();
    }

    /// <summary>Otra persona con el permiso de aprobar corta una concesión activa.</summary>
    public Result Revoke(Guid actorUserId, bool actorMayApprove, string? reason, DateTime now)
    {
        if (Status != EmergencyAccessGrantStatus.Active)
            return Result.Failure(EmergencyGrantErrors.NotActive);
        if (actorUserId == RequesterUserId)
            return Result.Failure(EmergencyGrantErrors.SelfRevocation);
        if (!actorMayApprove)
            return Result.Failure(EmergencyGrantErrors.ApproverNotAllowed);
        return End(EmergencyAccessGrantStatus.Revoked, actorUserId, reason, now);
    }

    /// <summary>Quien la pidió la suelta antes de vencer; no hace falta el permiso de aprobar.</summary>
    public Result Release(Guid actorUserId, string? reason, DateTime now)
    {
        if (Status != EmergencyAccessGrantStatus.Active)
            return Result.Failure(EmergencyGrantErrors.NotActive);
        if (actorUserId != RequesterUserId)
            return Result.Failure(EmergencyGrantErrors.NotRequester);
        return End(EmergencyAccessGrantStatus.Released, actorUserId, reason, now);
    }

    /// <summary>La vence el job: activa pasada su hora o solicitud sin aprobar fuera de plazo.</summary>
    public Result Expire(DateTime now)
    {
        if (!IsDueAt(now))
            return Result.Failure(EmergencyGrantErrors.NotDue);

        if (Status == EmergencyAccessGrantStatus.Active)
            EndedAtUtc = now;
        Status = EmergencyAccessGrantStatus.Expired;
        return Result.Success();
    }

    /// <summary>Las reglas propias de aprobar o rechazar, antes de que el caso de uso lea otros agregados.</summary>
    public Result Decide(Guid approverUserId, bool approverMayApprove, DateTime now)
    {
        if (Status == EmergencyAccessGrantStatus.Expired)
            return Result.Failure(EmergencyGrantErrors.Expired);
        if (Status != EmergencyAccessGrantStatus.Requested)
            return Result.Failure(EmergencyGrantErrors.NotPending);
        if (approverUserId == RequesterUserId)
            return Result.Failure(EmergencyGrantErrors.SelfApproval);
        if (!approverMayApprove)
            return Result.Failure(EmergencyGrantErrors.ApproverNotAllowed);
        if (now >= ApprovalDeadlineUtc)
            return Result.Failure(EmergencyGrantErrors.Expired);
        return Result.Success();
    }

    private Result End(EmergencyAccessGrantStatus status, Guid actorUserId, string? reason, DateTime now)
    {
        var parsed = PlatformReason.Create(reason);
        if (parsed.IsFailure)
            return Result.Failure(parsed.Error);

        Status = status;
        EndedAtUtc = now;
        EndedByUserId = actorUserId;
        EndReason = parsed.Value.Value;
        return Result.Success();
    }
}
