using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Platform.EmergencyGrants;

public sealed record EmergencyGrantResponse(
    Guid Id,
    Guid RequesterUserId,
    Guid? ApproverUserId,
    Guid TargetTenantId,
    Guid IncidentId,
    EmergencyAccessCapability Capability,
    EmergencyAccessGrantStatus Status,
    string Reason,
    string? TicketId,
    int RequestedDurationMinutes,
    DateTime RequestedAtUtc,
    DateTime ApprovalDeadlineUtc,
    DateTime? DecidedAtUtc,
    string? DecisionReason,
    DateTime? ActivatedAtUtc,
    DateTime? ExpiresAtUtc,
    DateTime? EndedAtUtc,
    Guid? EndedByUserId,
    string? EndReason
)
{
    public static EmergencyGrantResponse From(EmergencyAccessGrant grant) =>
        new(
            grant.Id,
            grant.RequesterUserId,
            grant.ApproverUserId,
            grant.TargetTenantId,
            grant.IncidentId,
            grant.Capability,
            grant.Status,
            grant.Reason,
            grant.TicketId,
            grant.RequestedDurationMinutes,
            grant.RequestedAtUtc,
            grant.ApprovalDeadlineUtc,
            grant.DecidedAtUtc,
            grant.DecisionReason,
            grant.ActivatedAtUtc,
            grant.ExpiresAtUtc,
            grant.EndedAtUtc,
            grant.EndedByUserId,
            grant.EndReason
        );
}
