using System.Linq.Expressions;
using System.Reflection;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Domain;
using BuildingBlocks.EfCore;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TaxVision.Notification.Domain.Authorization;
using TaxVision.Notification.Domain.Directory;
using TaxVision.Notification.Domain.Emailing.Layouts;
using TaxVision.Notification.Domain.Emailing.Sending;
using TaxVision.Notification.Domain.Emailing.Templates;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Onboarding;
using TaxVision.Notification.Domain.Permissions;
using TaxVision.Notification.Domain.Preferences;
using TaxVision.Notification.Domain.RateLimiting;
using TaxVision.Notification.Domain.Recipients;

namespace TaxVision.Notification.Infrastructure.Persistence;

/// <param name="tenantContext">
/// RBAC Fase 5 (RBAC_Hardening_Plan.md) — tenant del actor autenticado, poblado por
/// <c>JwtTenantContextMiddleware</c> desde el JWT. Alimenta el <c>HasQueryFilter</c> global
/// EmailLayout/EmailRecipient/EmailDeliveryLog deliberadamente NO implementan
/// <see cref="ITenantOwned"/> (System vs Tenant scope con TenantId nullable, o hijos
/// sin columna propia) — el filtro genérico no los alcanza, igual que en Scribe.
/// </param>
public sealed class NotificationDbContext(
    DbContextOptions<NotificationDbContext> options,
    ITenantContext tenantContext,
    ISecretProtector? secretProtector = null
) : DbContext(options), IUnitOfWork
{
    public DbSet<NotificationLog> NotificationLogs => Set<NotificationLog>();
    public DbSet<TaxVision.Notification.Domain.Emailing.Campaigns.CampaignDispatchSend> CampaignDispatchSends =>
        Set<TaxVision.Notification.Domain.Emailing.Campaigns.CampaignDispatchSend>();
    public DbSet<NotificationDispatchAttempt> NotificationDispatchAttempts => Set<NotificationDispatchAttempt>();
    public DbSet<SeatGateNotificationLog> SeatGateNotificationLogs => Set<SeatGateNotificationLog>();
    public DbSet<PushDeviceToken> PushDeviceTokens => Set<PushDeviceToken>();
    public DbSet<EmailTemplate> EmailTemplates => Set<EmailTemplate>();
    public DbSet<EmailTemplateVersion> EmailTemplateVersions => Set<EmailTemplateVersion>();
    public DbSet<EmailLayout> EmailLayouts => Set<EmailLayout>();
    public DbSet<OutboundEmailMessage> OutboundEmailMessages => Set<OutboundEmailMessage>();
    public DbSet<EmailRecipient> EmailRecipients => Set<EmailRecipient>();
    public DbSet<EmailDeliveryLog> EmailDeliveryLogs => Set<EmailDeliveryLog>();
    public DbSet<NotificationRecipientPermissionsProjection> NotificationRecipientPermissionsProjections =>
        Set<NotificationRecipientPermissionsProjection>();
    public DbSet<NotificationRecipientRolePermissionsProjection> NotificationRecipientRolePermissionsProjections =>
        Set<NotificationRecipientRolePermissionsProjection>();
    public DbSet<UserNotificationPreference> UserNotificationPreferences => Set<UserNotificationPreference>();

    /// <summary>
    /// Reminder Fase 10 — el primer directorio <c>userId → email</c> del servicio. Hasta ahora
    /// Notification solo sabía escribirle a quien viniera con la dirección dentro del propio evento.
    /// </summary>
    public DbSet<UserEmailDirectoryEntry> UserEmailDirectoryEntries => Set<UserEmailDirectoryEntry>();

    // Hermana de la anterior para los avisos cuyo destinatario es un cliente, no personal de la firma.
    public DbSet<CustomerEmailDirectoryEntry> CustomerEmailDirectoryEntries => Set<CustomerEmailDirectoryEntry>();

    // Proyección por canal (T7.3). Si no hay fila, política efectiva = ambos ON (opt-out).
    public DbSet<CustomerContactPolicyProjection> CustomerContactPolicyProjections =>
        Set<CustomerContactPolicyProjection>();
    public DbSet<ClientFormNotificationSettingsProjection> ClientFormNotificationSettingsProjections =>
        Set<ClientFormNotificationSettingsProjection>();

    // PayFlow (Fase 12) — resuelve la carrera OnboardingRegistrationReady/OnboardingReceiptReady.
    public DbSet<OnboardingReceiptLookup> OnboardingReceiptLookups => Set<OnboardingReceiptLookup>();

    // RBAC Fase 7 — proyecciones locales de permisos para AUTORIZACIÓN (perm_v enforcement),
    // distintas de NotificationRecipientPermissionsProjection/NotificationRecipientRolePermissionsProjection
    // de arriba (Fase 4, fan-out de notificaciones). Ver
    // TaxVision.Notification.Domain.Authorization.AuthzUserPermissionsProjection.
    public DbSet<AuthzUserPermissionsProjection> AuthzUserPermissionsProjections =>
        Set<AuthzUserPermissionsProjection>();
    public DbSet<AuthzRolePermissionsProjection> AuthzRolePermissionsProjections =>
        Set<AuthzRolePermissionsProjection>();

    // RateLimit Fase 2 — proyección local de "¿qué PlanCode tiene este tenant hoy?", mantenida
    // por TenantPlanCodeProjectionConsumer (evento de Subscription), consultada por
    // EfTenantPlanCodeReader para el rate limiting tiered. Ver TenantPlanCodeProjection.
    public DbSet<TenantPlanCodeProjection> TenantPlanCodeProjections => Set<TenantPlanCodeProjection>();

    // Fase 4 — proyecciones locales de audiencia (owner del tenant, cuenta de portal del cliente),
    // sembradas por reconciliación (pull a Auth) + eventos de ciclo de vida de usuario.
    public DbSet<TenantOwnerProjection> TenantOwnerProjections => Set<TenantOwnerProjection>();
    public DbSet<CustomerPortalAccountProjection> CustomerPortalAccountProjections =>
        Set<CustomerPortalAccountProjection>();

    // Cuentas de correo de la plataforma, editables en la consola; secretos cifrados.
    public DbSet<Domain.Emailing.Accounts.PlatformEmailAccount> PlatformEmailAccounts =>
        Set<Domain.Emailing.Accounts.PlatformEmailAccount>();

    // Clave de Apple del timbre de iPhone: una sola fila, cifrada.
    public DbSet<Domain.Pushing.AppleCallPushAccount> AppleCallPushAccounts =>
        Set<Domain.Pushing.AppleCallPushAccount>();

    // F3-01 (CA-21): con protector, el token push se guarda cifrado.
    internal bool EncryptsPushTokens => secretProtector is not null;

    // El convertidor guarda el protector: un modelo por protector (en el servicio hay uno solo).
    internal object? ModelProtector => secretProtector;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, NotificationModelCacheKeyFactory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
        if (secretProtector is not null)
            modelBuilder
                .Entity<PushDeviceToken>()
                .Property(t => t.Token)
                .HasConversion(new ProtectedTextConverter(secretProtector, PushTokenShape.IsLegacyPlain));
        modelBuilder.ApplyCustomerAssignmentProjection();
        modelBuilder.ApplyTenantTimeZoneProjection();
        ApplyFailClosedTenantFilter(modelBuilder);
        base.OnModelCreating(modelBuilder);
        // Al final: también cubre las proyecciones y tipos agregados arriba.
        modelBuilder.UseUtcDateTimes();
    }

    /// <summary>
    /// RBAC Fase 5 — tenant efectivo para el filtro, expuesto como miembro de ESTA instancia de
    /// DbContext (no del servicio inyectado directo): EF Core cachea el modelo compilado por tipo
    /// de DbContext, así que cerrar la expresión del filtro sobre <c>tenantContext</c> (constante
    /// externa) la congelaría con el valor del primer contexto construido en el proceso. Cerrar
    /// sobre <c>this</c> sí se reevalúa por-instancia.
    /// </summary>
    private Guid EffectiveTenantId => tenantContext.HasTenant ? tenantContext.TenantId : Guid.Empty;

    /// <summary>
    /// Safety net EF Core (defense-in-depth): filtra toda entidad <see cref="ITenantOwned"/> por
    /// el tenant del actor autenticado. Fail-closed — sin tenant en contexto, compara contra
    /// <see cref="Guid.Empty"/> (0 filas). <c>CampaignSchedulerService</c> (cross-tenant por
    /// diseño) usa <c>IgnoreQueryFilters()</c> explícito — ver EmailCampaignRepository.GetDueAsync.
    /// </summary>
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

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConflictException(
                "Persistence.ConcurrencyConflict",
                "The record changed while the operation was in progress.",
                ex
            );
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new ConflictException(
                "Persistence.UniqueConstraint",
                "A record with the same unique values already exists.",
                ex
            );
        }
    }
}
