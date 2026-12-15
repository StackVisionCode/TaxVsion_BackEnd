using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Auth.Domain.OfficeExports;

namespace TaxVision.Auth.Application.OfficeExports;

/// <summary>Estado del pedido para la pantalla de la oficina. Expired es una liberación que ya terminó.</summary>
public enum OfficeExportAccessState
{
    None,
    Pending,
    Released,
    Expired,
    Declined,
}

/// <summary>Lo que ve la oficina: nunca la nota interna ni quién respondió.</summary>
public sealed record OfficeExportAccessResponse(
    OfficeExportAccessState State,
    string? TicketNumber,
    DateTime? RequestedAtUtc,
    string? RequestedByName,
    DateTime? ResolvedAtUtc,
    DateTime? ReleasedUntilUtc,
    OfficeExportDeclineReason? DeclineReason
)
{
    public static readonly OfficeExportAccessResponse Empty = new(
        OfficeExportAccessState.None,
        null,
        null,
        null,
        null,
        null,
        null
    );
}

public sealed record GetOfficeExportAccessQuery(Guid TenantId);

public sealed record SendOfficeExportRequestCommand(Guid UserId, OfficeExportPurpose Purpose, string? Note);

/// <summary>Lo que el operador necesita para decidir, sin datos de los clientes de la oficina.</summary>
public sealed record OfficeExportRequestView(
    Guid Id,
    string TicketNumber,
    OfficeExportRequestStatus Status,
    Guid OfficeTenantId,
    string OfficeName,
    string OfficeSubDomain,
    OfficeExportOfficeState OfficeState,
    string? BlockReason,
    DateTime? ClosedWindowEndsAtUtc,
    OfficeExportPurpose Purpose,
    string? Note,
    DateTime RequestedAtUtc,
    Guid RequestedByUserId,
    string RequestedByName,
    string RequestedByEmail,
    string? RequestedByPhone,
    bool RequestedByIsOwner,
    bool RequestedByMfaEnabled,
    bool RequestedByIsActive,
    DateTime? ResolvedAtUtc,
    string? ResolvedByName,
    DateTime? ReleasedUntilUtc,
    OfficeExportDeclineReason? DeclineReason,
    string? OperatorNote,
    // Pasaron los días del recordatorio sin respuesta.
    bool IsOverdue
);

public sealed record ListOfficeExportRequestsQuery(OfficeExportRequestStatus? Status, Guid? OfficeTenantId);

public sealed record ReleaseOfficeExportCommand(
    Guid OperatorUserId,
    Guid RequestId,
    string? Note,
    PlatformOperatorStamp? Operator = null
);

public sealed record DeclineOfficeExportCommand(
    Guid OperatorUserId,
    Guid RequestId,
    OfficeExportDeclineReason Reason,
    string? Note,
    PlatformOperatorStamp? Operator = null
);

public sealed record GetOfficeExportPolicyQuery;

public sealed record UpdateOfficeExportPolicyCommand(
    int ReleaseDays,
    int ReminderDays,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record OfficeExportPolicyView(int ReleaseDays, int ReminderDays, DateTime? UpdatedAtUtc)
{
    public static OfficeExportPolicyView From(OfficeExportPolicy policy) =>
        // Los plazos por defecto no los cambió nadie: sin fecha.
        new(policy.ReleaseDays, policy.ReminderDays, policy.UpdatedBy == Guid.Empty ? null : policy.UpdatedAtUtc);
}
