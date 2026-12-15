using System.Linq.Expressions;
using System.Reflection;
using BuildingBlocks.Domain;
using BuildingBlocks.EfCore;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.ApplicationAccess;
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
using TaxVision.Auth.Infrastructure.Persistence.Projections;
using TaxVision.Auth.Onboarding.Application.Sagas;
using TaxVision.Auth.Onboarding.Domain.EmailVerification;
using TaxVision.Auth.Onboarding.Domain.SubdomainReservations;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Infrastructure.Persistence;

/// <summary>
/// RBAC Fase 5 (RBAC_Hardening_Plan.md) — <paramref name="tenantContext"/> es
/// <c>BuildingBlocks.Tenancy.ITenantContext</c>, poblado por
/// <c>JwtTenantContextMiddleware</c> desde el claim <c>tenant_id</c>. NO confundir con
/// <c>TaxVision.Auth.Api.Common.IResolvedTenantContext</c> (existente, distinto): ese es
/// pre-autenticación, resuelto por Host para saber a qué tenant pertenece un login/registro
/// antes de que exista un JWT — nunca alimenta este filtro EF.
/// </summary>
public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options, ITenantContext tenantContext)
    : DbContext(options),
        IUnitOfWork,
        IPendingChangesDiscarder
{
    // Tras un choque de RowVersion manejado por el handler: el commit del middleware no reintenta lo descartado.
    public void DiscardPendingChanges() => ChangeTracker.Clear();

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<TenantPlanLimits> TenantPlanLimits => Set<TenantPlanLimits>();
    public DbSet<User> Users => Set<User>();
    public DbSet<TenantSeatSlotProjection> TenantSeatSlotProjections => Set<TenantSeatSlotProjection>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserPermissionDeny> UserPermissionDenies => Set<UserPermissionDeny>();
    public DbSet<MfaMethod> MfaMethods => Set<MfaMethod>();
    public DbSet<MfaChallenge> MfaChallenges => Set<MfaChallenge>();
    public DbSet<RecoveryCode> RecoveryCodes => Set<RecoveryCode>();
    public DbSet<TrustedDevice> TrustedDevices => Set<TrustedDevice>();
    public DbSet<TenantMfaPolicy> TenantMfaPolicies => Set<TenantMfaPolicy>();
    public DbSet<PlatformSessionPolicy> PlatformSessionPolicies => Set<PlatformSessionPolicy>();
    public DbSet<ClosedOfficePortalPolicy> ClosedOfficePortalPolicies => Set<ClosedOfficePortalPolicy>();
    public DbSet<PlatformApplicationAccessPolicy> PlatformApplicationAccessPolicies =>
        Set<PlatformApplicationAccessPolicy>();
    public DbSet<PlatformApplicationAccessPolicyChange> PlatformApplicationAccessPolicyChanges =>
        Set<PlatformApplicationAccessPolicyChange>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<EmailVerificationToken> EmailVerificationTokens => Set<EmailVerificationToken>();
    public DbSet<PhoneVerificationToken> PhoneVerificationTokens => Set<PhoneVerificationToken>();
    public DbSet<AuthAuditLog> AuthAuditLogs => Set<AuthAuditLog>();
    public DbSet<PlatformAuditEntry> PlatformAuditEntries => Set<PlatformAuditEntry>();
    public DbSet<PlatformAuthorizationPolicy> PlatformAuthorizationPolicies => Set<PlatformAuthorizationPolicy>();
    public DbSet<PlatformAuthorizationPolicyChange> PlatformAuthorizationPolicyChanges =>
        Set<PlatformAuthorizationPolicyChange>();
    public DbSet<OperatorNoticeVersion> OperatorNoticeVersions => Set<OperatorNoticeVersion>();
    public DbSet<ReservedSubdomainEntry> ReservedSubdomainEntries => Set<ReservedSubdomainEntry>();
    public DbSet<OperatorAttestation> OperatorAttestations => Set<OperatorAttestation>();
    public DbSet<SecurityIncident> SecurityIncidents => Set<SecurityIncident>();
    public DbSet<SecurityIncidentOffice> SecurityIncidentOffices => Set<SecurityIncidentOffice>();
    public DbSet<SecurityIncidentNotice> SecurityIncidentNotices => Set<SecurityIncidentNotice>();
    public DbSet<EmergencyAccessGrant> EmergencyAccessGrants => Set<EmergencyAccessGrant>();
    public DbSet<PlatformAccessReview> PlatformAccessReviews => Set<PlatformAccessReview>();
    public DbSet<PlatformAccessReviewDecision> PlatformAccessReviewDecisions => Set<PlatformAccessReviewDecision>();
    public DbSet<OwnershipTransfer> OwnershipTransfers => Set<OwnershipTransfer>();
    public DbSet<IdentitySupportRequest> IdentitySupportRequests => Set<IdentitySupportRequest>();
    public DbSet<IdentitySupportPolicy> IdentitySupportPolicies => Set<IdentitySupportPolicy>();

    // Pedidos de exportación de oficinas bloqueadas o cerradas y sus plazos.
    public DbSet<OfficeExportRequest> OfficeExportRequests => Set<OfficeExportRequest>();
    public DbSet<OfficeExportPolicy> OfficeExportPolicies => Set<OfficeExportPolicy>();

    // SP-37: alertas de seguridad de la plataforma y sus umbrales.
    public DbSet<SecurityAlertPolicy> SecurityAlertPolicies => Set<SecurityAlertPolicy>();
    public DbSet<PlatformSecurityAlert> PlatformSecurityAlerts => Set<PlatformSecurityAlert>();

    // Idempotency-Key de las escrituras de plataforma (V2-F3-L05).
    public DbSet<Idempotency.AdminIdempotencyKey> AdminIdempotencyKeys => Set<Idempotency.AdminIdempotencyKey>();
    public DbSet<TenantDomain> TenantDomains => Set<TenantDomain>();
    public DbSet<TenantSubdomainReservation> TenantSubdomainReservations => Set<TenantSubdomainReservation>();
    public DbSet<TenantTermsAcceptance> TenantTermsAcceptances => Set<TenantTermsAcceptance>();
    public DbSet<UserTermsAcceptance> UserTermsAcceptances => Set<UserTermsAcceptance>();
    public DbSet<TenantOnboarding> TenantOnboardings => Set<TenantOnboarding>();
    public DbSet<OnboardingSubdomainReservation> OnboardingSubdomainReservations =>
        Set<OnboardingSubdomainReservation>();
    public DbSet<EmailVerificationChallenge> EmailVerificationChallenges => Set<EmailVerificationChallenge>();
    public DbSet<TermsVersion> TermsVersions => Set<TermsVersion>();
    public DbSet<TermsDraft> TermsDrafts => Set<TermsDraft>();
    public DbSet<TenantOnboardingProcessManager> OnboardingSagas => Set<TenantOnboardingProcessManager>();

    // RateLimit Fase 2 — proyección local de PlanCode por tenant (ver TaxVision.Auth.Domain.RateLimiting).
    public DbSet<TenantPlanCodeProjection> TenantPlanCodeProjections => Set<TenantPlanCodeProjection>();

    // Acuse por servicio del retiro: avance de cada retiro y sus pasos esperados.
    public DbSet<OffboardingRun> OffboardingRuns => Set<OffboardingRun>();
    public DbSet<OffboardingRunStep> OffboardingRunSteps => Set<OffboardingRunStep>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
        ApplyFailClosedTenantFilter(modelBuilder);
        base.OnModelCreating(modelBuilder);
        // Al final: también cubre las proyecciones y tipos agregados arriba.
        modelBuilder.UseUtcDateTimes();
    }

    // RBAC Fase 5 — el filtro NO debe cerrar sobre `tenantContext` directo: EF Core cachea el
    // modelo compilado por tipo de DbContext (no por instancia), así que un Expression.Constant
    // sobre el servicio inyectado quedaría congelado con el valor del PRIMER AuthDbContext jamás
    // construido en el proceso — todas las requests siguientes (con su propio ITenantContext
    // scoped) leerían ese primer tenant para siempre. En cambio, cerrar sobre `this` (la propia
    // instancia de DbContext) sí se reevalúa por-instancia: EF Core reconoce ese patrón y lo trata
    // como parámetro, no como constante congelada — por eso el filtro llama a EffectiveTenantId
    // (miembro de este DbContext) en vez de leer tenantContext directo.
    private Guid EffectiveTenantId => tenantContext.HasTenant ? tenantContext.TenantId : Guid.Empty;

    // Safety net EF Core: toda entidad ITenantOwned queda filtrada por el tenant del actor
    // autenticado. Fail-closed (mismo criterio que GrowthDbContext): sin tenant en contexto,
    // compara contra Guid.Empty (0 filas) en vez de abrir todo. Jobs de background que necesitan
    // cross-tenant (PermissionsBackfillService, SystemRolePermissionsSyncService,
    // AuthMaintenanceService, TenantDomainBackfillService, PlatformAdmin*Service) usan
    // IgnoreQueryFilters() explícito — ver comentario en cada uno.
    private void ApplyFailClosedTenantFilter(ModelBuilder modelBuilder)
    {
        var contextConstant = Expression.Constant(this);
        var effectiveTenantIdAccess = Expression.Property(contextConstant, nameof(EffectiveTenantId));

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(ITenantOwned).IsAssignableFrom(entityType.ClrType))
                continue;

            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var tenantProperty = Expression.Property(parameter, nameof(ITenantOwned.TenantId));

            var filter = Expression.Lambda(Expression.Equal(tenantProperty, effectiveTenantIdAccess), parameter);
            modelBuilder.Entity(entityType.ClrType).HasQueryFilter(filter);
        }
    }

    // Los eventos de dominio no se despachan aquí: Wolverine los saca de los agregados al confirmar
    // (UseTaxVisionDomainEvents en Program.cs). Fuera de un handler, guardar con TransactionalJobUnit.
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new ConflictException(
                "Persistence.UniqueConstraint",
                "A record with the same unique values already exists.",
                ex
            );
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConflictException(
                "Persistence.ConcurrencyConflict",
                "The record was updated by another process. Refresh and retry the operation.",
                ex
            );
        }
    }
}
