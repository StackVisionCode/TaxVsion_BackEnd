using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Offices;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Roles;
using Wolverine;

namespace TaxVision.Auth.Application.Platform.SecurityAlerts;

/// <summary>
/// SP-37: pasos del barrido de alertas de seguridad. <see cref="DetectAsync"/> lee fuera de la unidad;
/// <see cref="RaiseAsync"/> guarda una alerta y su aviso por el outbox de su propia unidad.
/// </summary>
public static class SecurityAlertSweep
{
    /// <summary>Cuánto hacia atrás se miran los hechos sueltos; la clave única evita repetir los ya avisados.</summary>
    public static readonly TimeSpan FactLookback = TimeSpan.FromHours(1);

    public static async Task<IReadOnlyList<SecurityAlertCandidate>> DetectAsync(
        SecurityAlertPolicy policy,
        ISecurityAlertSignals signals,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var found = new List<SecurityAlertCandidate>();
        var loginSince = nowUtc - policy.FailedLoginWindow;

        foreach (var row in await signals.FailedSignInsByAccountAsync(loginSince, policy.FailedLoginsPerAccount, ct))
            found.Add(Counted(SecurityAlertKind.FailedLoginsByAccount, row, policy.FailedLoginWindowMinutes));
        foreach (var row in await signals.FailedSignInsByIpAsync(loginSince, policy.FailedLoginsPerIp, ct))
            found.Add(Counted(SecurityAlertKind.FailedLoginsByIp, row, policy.FailedLoginWindowMinutes));
        foreach (
            var row in await signals.AccessDeniedByUserAsync(
                nowUtc - policy.AccessDeniedWindow,
                policy.AccessDeniedPerUser,
                ct
            )
        )
            found.Add(Counted(SecurityAlertKind.AccessDeniedByUser, row, policy.AccessDeniedWindowMinutes));

        var factsSince = nowUtc - FactLookback;
        if (policy.AlertOnPrivilegedChanges)
            found.AddRange(await PrivilegedChangesAsync(signals, factsSince, ct));
        if (policy.AlertOnSupportActions)
            found.AddRange(
                (await signals.SupportActionsAsync(factsSince, ct)).Select(action => new SecurityAlertCandidate(
                    action.Applied ? SecurityAlertKind.SupportActionApplied : SecurityAlertKind.SupportActionRequested,
                    action.TenantId,
                    action.TargetUserId,
                    null,
                    1,
                    0,
                    action.RequestId,
                    action.Kind
                ))
            );

        return found;
    }

    /// <summary>Guarda la alerta y publica el aviso; <c>false</c> si ya estaba avisada.</summary>
    public static async Task<bool> RaiseAsync(
        SecurityAlertCandidate candidate,
        DateTime nowUtc,
        ISecurityAlertStore alerts,
        IMessageBus bus,
        string correlationId,
        CancellationToken ct
    )
    {
        if (await alerts.ExistsAsync(candidate.DedupeKey(nowUtc), ct))
            return false;
        // Umbral: una por sujeto y ventana aunque el tramo cambie en medio.
        if (
            SecurityAlertKind.IsThreshold(candidate.Kind)
            && await alerts.RaisedSinceAsync(
                candidate.Kind,
                candidate.SubjectKey,
                nowUtc - TimeSpan.FromMinutes(candidate.WindowMinutes),
                ct
            )
        )
            return false;

        var alert = PlatformSecurityAlert.Raise(candidate, nowUtc);
        await alerts.AddAsync(alert, ct);
        await bus.PublishAsync(
            new PlatformSecurityAlertRaisedIntegrationEvent
            {
                TenantId = PlatformTenant.Id,
                AlertId = alert.Id,
                Kind = alert.Kind,
                SubjectTenantId = alert.SubjectTenantId,
                SubjectUserId = alert.SubjectUserId,
                MaskedIp = PlatformOffice.MaskIp(alert.SubjectIp),
                Count = alert.Count,
                WindowMinutes = alert.WindowMinutes,
                Detail = alert.Detail,
                DetectedAtUtc = alert.DetectedAtUtc,
                CorrelationId = correlationId,
            }
        );
        return true;
    }

    private static SecurityAlertCandidate Counted(string kind, SecuritySubjectCount row, int windowMinutes) =>
        new(kind, row.TenantId, row.UserId, row.IpAddress, row.Count, windowMinutes);

    private static async Task<IReadOnlyList<SecurityAlertCandidate>> PrivilegedChangesAsync(
        ISecurityAlertSignals signals,
        DateTime sinceUtc,
        CancellationToken ct
    )
    {
        var found = new List<SecurityAlertCandidate>();
        foreach (var change in await signals.RoleChangesAsync(sinceUtc, ct))
        {
            var granted = SecurityAlertRules.GrantedPrivilegedRoles(change.Roles, change.PreviousRoles);
            if (granted.Count == 0)
                continue;
            var kind = granted.Contains(Role.SystemPlatformOwner)
                ? SecurityAlertKind.OwnerChanged
                : SecurityAlertKind.PrivilegedRoleGranted;
            found.Add(
                new SecurityAlertCandidate(
                    kind,
                    change.TenantId,
                    change.TargetUserId,
                    null,
                    1,
                    0,
                    change.AuditId,
                    string.Join(", ", granted)
                )
            );
        }

        found.AddRange(
            (await signals.OwnershipTransfersAcceptedAsync(sinceUtc, ct)).Select(fact =>
                Fact(SecurityAlertKind.OwnerChanged, fact, nameof(OwnershipTransfer))
            )
        );
        found.AddRange(
            (await signals.AdminsRestoredAsync(sinceUtc, ct)).Select(fact =>
                Fact(SecurityAlertKind.PrivilegedRoleGranted, fact, Role.SystemTenantAdmin)
            )
        );
        return found;
    }

    private static SecurityAlertCandidate Fact(string kind, SecurityAuditFact fact, string detail) =>
        new(kind, fact.TenantId, fact.UserId, null, 1, 0, fact.AuditId, detail);
}
