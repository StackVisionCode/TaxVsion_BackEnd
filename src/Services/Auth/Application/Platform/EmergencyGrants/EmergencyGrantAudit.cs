using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Platform.EmergencyGrants;

/// <summary>Acciones de la concesión de emergencia en la auditoría de plataforma. El motivo viaja aparte.</summary>
public static class EmergencyGrantAudit
{
    public const string Resource = "EmergencyAccessGrant";

    public const string Requested = "emergency_grant.requested";
    public const string Approved = "emergency_grant.approved";
    public const string Rejected = "emergency_grant.rejected";
    public const string Revoked = "emergency_grant.revoked";
    public const string Released = "emergency_grant.released";
    public const string Expired = "emergency_grant.expired";

    // Motivos fijos del job (la auditoría pide 10 a 500 caracteres).
    public const string ExpiryReason = "Emergency access reached its expiry time.";
    public const string RequestExpiryReason = "Emergency access request was not approved in time.";

    public static object Snapshot(EmergencyAccessGrant grant) =>
        new
        {
            status = grant.Status.ToString(),
            capability = grant.Capability.ToString(),
            incidentId = grant.IncidentId,
            requesterUserId = grant.RequesterUserId,
            approverUserId = grant.ApproverUserId,
            durationMinutes = grant.RequestedDurationMinutes,
            approvalDeadlineUtc = grant.ApprovalDeadlineUtc,
            activatedAtUtc = grant.ActivatedAtUtc,
            expiresAtUtc = grant.ExpiresAtUtc,
            endedAtUtc = grant.EndedAtUtc,
            endedByUserId = grant.EndedByUserId,
        };
}
