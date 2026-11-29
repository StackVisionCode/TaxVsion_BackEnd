using System.Linq.Expressions;
using System.Reflection;
using BuildingBlocks.Domain;
using BuildingBlocks.EfCore;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.Documents.Domain.Branding;
using TaxVision.Documents.Domain.Generations;
using TaxVision.Documents.Domain.Offices;
using TaxVision.Documents.Domain.Permissions;
using TaxVision.Documents.Domain.RateLimiting;

namespace TaxVision.Documents.Infrastructure.Persistence;

/// <summary>
/// DbContext del servicio Documents. Persiste el estado del aggregate ANTES de drenar sus domain
/// events al outbox durable de Wolverine (misma transacción ambiental).
///
/// Filtro global fail-closed por ITenantOwned: dentro de un scope de Wolverine (consumer/job) el
/// ITenantContext ambiental está vacío → el filtro colapsa a Guid.Empty → los repos que corren en
/// ese scope deben usar .IgnoreQueryFilters() con un tenantId EXPLÍCITO (ver la guía de
/// IgnoreQueryFilters/Wolverine). GetByFileIdAsync es cross-tenant deliberado (correlación de un
/// evento de CloudStorage) y valida el tenant contra la generación encontrada.
/// </summary>
public sealed class DocumentsDbContext(DbContextOptions<DocumentsDbContext> options, ITenantContext tenantContext)
    : DbContext(options),
        IUnitOfWork
{
    private readonly ITenantContext _tenantContext = tenantContext;

    public DbSet<DocumentGeneration> DocumentGenerations => Set<DocumentGeneration>();
    public DbSet<DocumentBranding> DocumentBrandings => Set<DocumentBranding>();
    public DbSet<TenantLogoRef> TenantLogoRefs => Set<TenantLogoRef>();
    public DbSet<OfficeLanguageRef> OfficeLanguageRefs => Set<OfficeLanguageRef>();
    public DbSet<AuthzUserPermissionsProjection> AuthzUserPermissionsProjections =>
        Set<AuthzUserPermissionsProjection>();
    public DbSet<AuthzRolePermissionsProjection> AuthzRolePermissionsProjections =>
        Set<AuthzRolePermissionsProjection>();

    // RateLimit Fase 2 — proyección local de PlanCode por tenant (ver TenantPlanCodeProjectionConsumer).
    public DbSet<TenantPlanCodeProjection> TenantPlanCodeProjections => Set<TenantPlanCodeProjection>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
        modelBuilder.ApplyTenantTimeZoneProjection();
        ApplyFailClosedTenantFilters(modelBuilder);
        base.OnModelCreating(modelBuilder);
        // Al final: también cubre las proyecciones y tipos agregados arriba.
        modelBuilder.UseUtcDateTimes();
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

    private void ApplyFailClosedTenantFilters(ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(ITenantOwned).IsAssignableFrom(entity.ClrType))
                continue;

            var parameter = Expression.Parameter(entity.ClrType, "entity");
            var tenantProperty = Expression.Property(parameter, nameof(ITenantOwned.TenantId));
            var tenantFilterIdProperty =
                typeof(DocumentsDbContext).GetProperty(
                    nameof(TenantFilterId),
                    BindingFlags.Instance | BindingFlags.NonPublic
                ) ?? throw new InvalidOperationException("Tenant filter property was not found.");
            var tenantFilterId = Expression.Property(Expression.Constant(this), tenantFilterIdProperty);
            var filter = Expression.Lambda(Expression.Equal(tenantProperty, tenantFilterId), parameter);

            modelBuilder.Entity(entity.ClrType).HasQueryFilter(filter);
        }
    }

    // Guid.Empty nunca es un tenant válido: cuando no hay tenant ambiental (scope de Wolverine),
    // el filtro compara contra Empty → cero filas, en vez de abrir acceso cross-tenant.
    private Guid TenantFilterId => _tenantContext.HasTenant ? _tenantContext.TenantId : Guid.Empty;
}
