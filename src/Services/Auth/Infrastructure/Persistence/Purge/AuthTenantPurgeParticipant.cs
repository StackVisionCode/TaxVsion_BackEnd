using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Credentials;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.Offboarding;
using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.RateLimiting;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.TenantDomains;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Projections;
using TaxVision.Auth.Onboarding.Application.Sagas;
using TaxVision.Auth.Onboarding.Domain.SubdomainReservations;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Infrastructure.Persistence.Purge;

/// <summary>
/// V2-F5-L11: borra en la base de Auth los usuarios, roles, sesiones, MFA, invitaciones, onboarding y proyecciones de
/// una oficina purgada, hijas primero. No toca nada del tenant plataforma: la auditoría de operadores y el registro de
/// incidentes son filas de la plataforma que nombran a la oficina en <c>TargetTenantId</c>/<c>OfficeTenantId</c> y
/// se conservan por ley. También se conservan las aceptaciones de términos de la oficina (auditoría, decisión del
/// dueño). Corre dentro de la transacción del consumidor.
/// </summary>
public sealed class AuthTenantPurgeParticipant(AuthDbContext db) : ITenantPurgeParticipant
{
    public const string ServiceName = "Auth";

    public string Service => ServiceName;

    /// <summary>Tablas que se borran, en el orden del borrado.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(RefreshToken),
        typeof(UserSession),
        typeof(MfaChallenge),
        typeof(MfaMethod),
        typeof(RecoveryCode),
        typeof(TrustedDevice),
        typeof(PasswordResetToken),
        typeof(EmailVerificationToken),
        typeof(PhoneVerificationToken),
        typeof(UserRole),
        typeof(UserPermissionDeny),
        typeof(RolePermission),
        typeof(Invitation),
        typeof(OffboardingRunStep),
        typeof(OffboardingRun),
        typeof(TenantSeatSlotProjection),
        typeof(TenantPlanCodeProjection),
        typeof(AuthAuditLog),
        typeof(OwnershipTransfer),
        typeof(OnboardingCodeReservation),
        typeof(OnboardingSubdomainReservation),
        typeof(TenantOnboarding),
        typeof(TenantOnboardingProcessManager),
        typeof(User),
        typeof(Role),
        typeof(TenantMfaPolicy),
        typeof(TenantPlanLimits),
    ];

    /// <summary>Tablas que no se borran, con su motivo.</summary>
    public static IReadOnlyDictionary<Type, string> RetainedEntities { get; } =
        new Dictionary<Type, string>
        {
            // Excepciones legales fijas: filas de la plataforma que nombran a la oficina.
            [typeof(PlatformAuditEntry)] = "operator_audit: append-only operator audit (platform rows).",
            [typeof(SecurityIncident)] = "security_incident_register (platform rows).",
            [typeof(SecurityIncidentOffice)] = "security_incident_register: office id and counts only.",
            [typeof(SecurityIncidentNotice)] = "security_incident_register: office notices.",
            [typeof(OperatorAttestation)] = "security_incident_register: operator attestations (platform rows).",
            [typeof(EmergencyAccessGrant)] = "security_incident_register: emergency access to the office.",
            // Auditoría de la oficina: quién aceptó los términos y cuándo (decisión del dueño). CP-19:
            // TermsAcceptanceRetentionJob le quita IP y navegador al vencer el plazo.
            [typeof(TenantTermsAcceptance)] = TenantPurgeLegalExceptions.OfficeAuditRecords,
            [typeof(UserTermsAcceptance)] = TenantPurgeLegalExceptions.OfficeAuditRecords,
            // Registro de oficinas: la oficina cerrada se sigue resolviendo por su host (cerrada, no desconocida).
            [typeof(Tenant)] = "Office registry: closed-office resolution and export window.",
            [typeof(TenantDomain)] =
                "Host registry of the office: resolution as closed; the startup backfill would recreate it.",
            // Solo del tenant plataforma.
            [typeof(PlatformAccessReview)] = "Platform access reviews (platform tenant only).",
            [typeof(PlatformAccessReviewDecision)] = "Platform access review decisions (platform tenant only).",
            [typeof(OperatorNoticeVersion)] = "Operator notice versions (platform tenant only).",
            [typeof(IdentitySupportRequest)] = "Identity support requests (platform tenant only; name the office).",
            [typeof(OfficeExportRequest)] = "Office data export requests (platform tenant only; name the office).",
            [typeof(ReservedSubdomainEntry)] = "Platform-wide reserved subdomain list (no office data).",
        };

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty)
            return new TenantPurgeOutcome(0);

        var users = db.Users.IgnoreQueryFilters().Where(u => u.TenantId == tenantId);
        var roles = db.Roles.IgnoreQueryFilters().Where(r => r.TenantId == tenantId);
        var runs = db.OffboardingRuns.IgnoreQueryFilters().Where(r => r.TenantId == tenantId);
        var onboardings = db.TenantOnboardings.IgnoreQueryFilters().Where(o => o.TenantId == tenantId);

        long deleted = 0;
        deleted += await db
            .RefreshTokens.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.UserSessions.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .MfaChallenges.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.MfaMethods.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .RecoveryCodes.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TrustedDevices.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .PasswordResetTokens.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .EmailVerificationTokens.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .PhoneVerificationTokens.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .UserRoles.IgnoreQueryFilters()
            .Where(x => users.Any(u => u.Id == x.UserId) || roles.Any(r => r.Id == x.RoleId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .UserPermissionDenies.IgnoreQueryFilters()
            .Where(x => users.Any(u => u.Id == x.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<RolePermission>()
            .IgnoreQueryFilters()
            .Where(x => roles.Any(r => r.Id == x.RoleId))
            .ExecuteDeleteAsync(ct);
        deleted += await db.Invitations.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .OffboardingRunSteps.IgnoreQueryFilters()
            .Where(x => runs.Any(r => r.Id == x.RunId))
            .ExecuteDeleteAsync(ct);
        deleted += await runs.ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantSeatSlotProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        // Auditoría propia de la oficina: sin trigger, se borra (la de operadores no se toca).
        deleted += await db
            .AuthAuditLogs.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .OwnershipTransfers.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Set<OnboardingCodeReservation>()
            .IgnoreQueryFilters()
            .Where(x => onboardings.Any(o => o.Id == x.OnboardingId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .OnboardingSubdomainReservations.IgnoreQueryFilters()
            .Where(x => onboardings.Any(o => o.Id == x.OnboardingId))
            .ExecuteDeleteAsync(ct);
        deleted += await onboardings.ExecuteDeleteAsync(ct);
        deleted += await db
            .OnboardingSagas.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await users.ExecuteDeleteAsync(ct);
        deleted += await roles.ExecuteDeleteAsync(ct);
        deleted += await db.TenantMfaPolicies.IgnoreQueryFilters().Where(x => x.Id == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db.TenantPlanLimits.IgnoreQueryFilters().Where(x => x.Id == tenantId).ExecuteDeleteAsync(ct);
        await StampRetainedAcceptancesAsync(tenantId, ct);

        return new TenantPurgeOutcome(deleted, RetainedLegalExceptions: await RetainedAsync(tenantId, ct));
    }

    // CP-19: marca la fecha de la purga en las aceptaciones conservadas. Idempotente.
    private async Task StampRetainedAcceptancesAsync(Guid tenantId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await db
            .TenantTermsAcceptances.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.TenantPurgedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TenantPurgedAtUtc, now), ct);
        // IgnoreQueryFilters: la purga corre sin usuario; la oficina va en el predicado
        await db
            .UserTermsAcceptances.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.TenantPurgedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TenantPurgedAtUtc, now), ct);
    }

    // Solo se reporta lo que de verdad existe para esta oficina (criterio de Documents).
    private async Task<IReadOnlyList<string>> RetainedAsync(Guid tenantId, CancellationToken ct)
    {
        var retained = new List<string>();
        if (await db.PlatformAuditEntries.IgnoreQueryFilters().AnyAsync(x => x.TargetTenantId == tenantId, ct))
            retained.Add(TenantPurgeLegalExceptions.OperatorAudit);

        var incidents =
            await db.SecurityIncidentOffices.IgnoreQueryFilters().AnyAsync(x => x.OfficeTenantId == tenantId, ct)
            || await db.SecurityIncidentNotices.IgnoreQueryFilters().AnyAsync(x => x.OfficeTenantId == tenantId, ct)
            || await db.EmergencyAccessGrants.IgnoreQueryFilters().AnyAsync(x => x.TargetTenantId == tenantId, ct);
        if (incidents)
            retained.Add(TenantPurgeLegalExceptions.SecurityIncidentRegister);

        if (
            await db.TenantTermsAcceptances.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenantId, ct)
            // IgnoreQueryFilters: la purga corre sin usuario; la oficina va en el predicado
            || await db.UserTermsAcceptances.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenantId, ct)
        )
            retained.Add(TenantPurgeLegalExceptions.OfficeAuditRecords);
        return retained;
    }
}
