using System.Linq.Expressions;
using System.Reflection;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Domain;
using BuildingBlocks.EfCore;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.Sms.Domain.Customers;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.Permissions;
using TaxVision.Sms.Domain.Providers;
using TaxVision.Sms.Domain.RateLimiting;
using TaxVision.Sms.Domain.Rates;
using TaxVision.Sms.Domain.Webhooks;

namespace TaxVision.Sms.Infrastructure.Persistence;

/// <summary>DbContext del servicio SMS. Filtro global fail-closed por tenant (safety net) sobre toda
/// entidad <see cref="ITenantOwned"/>; traduce violaciones de índice único a <see cref="ConflictException"/>.</summary>
public sealed class SmsDbContext(DbContextOptions<SmsDbContext> options, ITenantContext tenantContext)
    : DbContext(options),
        IUnitOfWork
{
    public DbSet<SmsMessage> SmsMessages => Set<SmsMessage>();
    public DbSet<SmsMedia> SmsMedia => Set<SmsMedia>();
    public DbSet<SmsOptOut> SmsOptOuts => Set<SmsOptOut>();
    public DbSet<ProcessedWebhook> ProcessedWebhooks => Set<ProcessedWebhook>();
    public DbSet<PendingDeliveryReceipt> PendingDeliveryReceipts => Set<PendingDeliveryReceipt>();

    // Tarifas por segmento de la plataforma (sin oficina) para el coste estimado.
    public DbSet<SmsRate> SmsRates => Set<SmsRate>();

    // Cuentas de la plataforma en los proveedores (secretos cifrados) y el orden de envío.
    public DbSet<SmsProviderAccount> SmsProviderAccounts => Set<SmsProviderAccount>();
    public DbSet<SmsRoutingPolicy> SmsRoutingPolicies => Set<SmsRoutingPolicy>();

    // RBAC Fase 7 — proyección local de permisos (mantenida por los eventos de Auth) que consulta
    // ProjectionPermissionsSource para autorizar [HasPermission] sin llamar a Auth en el hot path.
    public DbSet<UserPermissionsProjection> UserPermissionsProjections => Set<UserPermissionsProjection>();
    public DbSet<RolePermissionsProjection> RolePermissionsProjections => Set<RolePermissionsProjection>();

    // RateLimit Fase 2 — proyección local de plan-code (mantenida por los eventos de Subscription).
    public DbSet<TenantPlanCodeProjection> TenantPlanCodeProjections => Set<TenantPlanCodeProjection>();

    // P2 — proyección compartida de asignaciones cliente↔staff (kit BuildingBlocks.CustomerVisibility),
    // mantenida por el snapshot CustomerAssignmentsChanged de Customer. Filtra la visibilidad por asignación.
    public DbSet<CustomerAssignmentProjection> CustomerAssignmentProjections => Set<CustomerAssignmentProjection>();

    // SMS-16 — política de contacto del cliente (canal SMS), mantenida por los eventos de Customer.
    public DbSet<CustomerContactPolicyProjection> CustomerContactPolicyProjections =>
        Set<CustomerContactPolicyProjection>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
        modelBuilder.ApplyCustomerAssignmentProjection();
        ApplyFailClosedTenantFilter(modelBuilder);
        base.OnModelCreating(modelBuilder);
        // Al final: también cubre las proyecciones y tipos agregados arriba.
        modelBuilder.UseUtcDateTimes();
    }

    // Ver NotesDbContext: se cierra sobre `this` (no sobre el tenantContext inyectado) porque EF cachea
    // el modelo compilado por tipo de DbContext.
    private Guid EffectiveTenantId => tenantContext.HasTenant ? tenantContext.TenantId : Guid.Empty;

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
