using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Auth.Domain.Ownership;

namespace TaxVision.Auth.Application.Ownership;

// Oficina (CRM): el tenant y el usuario salen del token.
public sealed record GetOwnershipStateQuery(Guid TenantId, Guid UserId);

public sealed record StartOwnershipTransferCommand(Guid TenantId, Guid UserId, Guid ToUserId);

public sealed record AcceptOwnershipTransferCommand(Guid TenantId, Guid UserId, Guid TransferId);

public sealed record DeclineOwnershipTransferCommand(Guid TenantId, Guid UserId, Guid TransferId);

public sealed record CancelOwnershipTransferCommand(Guid TenantId, Guid UserId, Guid TransferId);

public sealed record RevertOwnershipTransferCommand(Guid TenantId, Guid UserId, Guid TransferId);

/// <summary>El dueño actual se opone a un cambio de dueño registrado por soporte.</summary>
public sealed record RejectSupportOwnerChangeCommand(Guid TenantId, Guid UserId, Guid RequestId);

public sealed record OwnershipTransferView(
    Guid Id,
    Guid FromUserId,
    string FromName,
    Guid ToUserId,
    string ToName,
    OwnershipTransferStatus Status,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? AcceptedAtUtc,
    DateTime? RevertibleUntilUtc
);

public sealed record SupportOwnerChangeView(
    Guid Id,
    string TicketNumber,
    Guid NewOwnerUserId,
    string NewOwnerName,
    DateTime RequestedAtUtc,
    DateTime EligibleAtUtc
);

/// <summary>Lo que ve un administrador: el dueño, la transferencia abierta y el cambio por soporte pendiente.</summary>
public sealed record OwnershipStateResponse(
    Guid? OwnerUserId,
    bool IsOwner,
    OwnershipTransferView? Transfer,
    SupportOwnerChangeView? SupportChange,
    int AcceptDays,
    int RevertDays
);

// Consola de plataforma.
public sealed record ListIdentitySupportRequestsQuery(
    IdentitySupportRequestStatus? Status = null,
    Guid? TenantId = null,
    Guid? UserId = null
);

public sealed record RequestSupportMfaResetCommand(
    Guid OperatorUserId,
    Guid TargetUserId,
    string? TicketNumber,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record RequestSupportOwnerChangeCommand(
    Guid OperatorUserId,
    Guid TenantId,
    Guid NewOwnerUserId,
    string? TicketNumber,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record ApplyIdentitySupportRequestCommand(
    Guid OperatorUserId,
    Guid RequestId,
    PlatformOperatorStamp? Operator = null
);

public sealed record CancelIdentitySupportRequestCommand(
    Guid OperatorUserId,
    Guid RequestId,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record IdentitySupportRequestResponse(
    Guid Id,
    IdentitySupportRequestKind Kind,
    IdentitySupportRequestStatus Status,
    Guid TargetTenantId,
    string? OfficeName,
    Guid TargetUserId,
    string TargetName,
    string TargetEmail,
    string TargetActorType,
    Guid? NewOwnerUserId,
    string? NewOwnerName,
    string TicketNumber,
    string Reason,
    Guid RequestedByUserId,
    string RequestedByName,
    DateTime RequestedAtUtc,
    DateTime EligibleAtUtc,
    DateTime? ClosedAtUtc,
    Guid? ClosedByUserId,
    string? ClosedByName,
    string? CloseReason
);

public sealed record GetIdentitySupportPolicyQuery;

public sealed record UpdateIdentitySupportPolicyCommand(
    int MfaResetWaitHours,
    int OwnerChangeWaitDays,
    int TransferAcceptDays,
    int TransferRevertDays,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record IdentitySupportPolicyView(
    int MfaResetWaitHours,
    int OwnerChangeWaitDays,
    int TransferAcceptDays,
    int TransferRevertDays,
    DateTime? UpdatedAtUtc
)
{
    public static IdentitySupportPolicyView From(IdentitySupportPolicy policy) =>
        new(
            policy.MfaResetWaitHours,
            policy.OwnerChangeWaitDays,
            policy.TransferAcceptDays,
            policy.TransferRevertDays,
            // Los plazos por defecto no los cambió nadie: sin fecha.
            policy.UpdatedBy == Guid.Empty
                ? null
                : policy.UpdatedAtUtc
        );
}
