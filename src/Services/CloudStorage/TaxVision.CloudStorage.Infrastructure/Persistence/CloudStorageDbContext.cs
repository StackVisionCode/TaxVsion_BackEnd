using System.Linq.Expressions;
using System.Reflection;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Domain;
using BuildingBlocks.EfCore;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.CustomerAccess;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.FileTypes;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Domain.Moderation;
using TaxVision.CloudStorage.Domain.Permissions;
using TaxVision.CloudStorage.Domain.Platform;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Domain.RateLimiting;
using TaxVision.CloudStorage.Domain.Sharing;

namespace TaxVision.CloudStorage.Infrastructure.Persistence;

/// <param name="tenantContext">
/// RBAC Fase 5 (RBAC_Hardening_Plan.md) — tenant del actor autenticado, poblado por
/// <c>JwtTenantContextMiddleware</c> desde el JWT. Alimenta el <c>HasQueryFilter</c> global
/// fail-closed (safety net EF Core).
/// </param>
public sealed class CloudStorageDbContext(DbContextOptions<CloudStorageDbContext> options, ITenantContext tenantContext)
    : DbContext(options),
        IUnitOfWork
{
    public DbSet<FileObject> Files => Set<FileObject>();
    public DbSet<TenantStorageLimit> StorageLimits => Set<TenantStorageLimit>();
    public DbSet<HeldFile> HeldFiles => Set<HeldFile>();
    public DbSet<SignatureRequestRetention> SignatureRequestRetentions => Set<SignatureRequestRetention>();
    public DbSet<StorageReservation> StorageReservations => Set<StorageReservation>();
    public DbSet<TenantCloudConnection> CloudConnections => Set<TenantCloudConnection>();
    public DbSet<TenantStoragePolicy> StoragePolicies => Set<TenantStoragePolicy>();
    public DbSet<CloudProviderOAuthState> CloudProviderOAuthStates => Set<CloudProviderOAuthState>();
    public DbSet<TenantCloudFileCopy> CloudFileCopies => Set<TenantCloudFileCopy>();
    public DbSet<TenantCloudFolder> CloudFolders => Set<TenantCloudFolder>();
    public DbSet<CloudConnectionAuditEntry> CloudConnectionAuditEntries => Set<CloudConnectionAuditEntry>();

    // Apps de Google Drive, OneDrive y Dropbox: de la plataforma, fuera del filtro.
    public DbSet<DriveProviderApp> DriveProviderApps => Set<DriveProviderApp>();
    public DbSet<TenantExternalDriveAccess> ExternalDriveAccesses => Set<TenantExternalDriveAccess>();
    public DbSet<StorageAccessLog> AccessLogs => Set<StorageAccessLog>();
    public DbSet<Folder> Folders => Set<Folder>();
    public DbSet<ShareLink> ShareLinks => Set<ShareLink>();
    public DbSet<DmcaNotice> DmcaNotices => Set<DmcaNotice>();

    // Idempotency-Key de las escrituras de plataforma (24 h). No es de una oficina: fuera del filtro.
    public DbSet<Idempotency.AdminIdempotencyKey> AdminIdempotencyKeys => Set<Idempotency.AdminIdempotencyKey>();
    public DbSet<CustomerDocumentAccessRule> CustomerDocumentAccessRules => Set<CustomerDocumentAccessRule>();
    public DbSet<CustomerAccessRuleAudit> CustomerAccessRuleAudits => Set<CustomerAccessRuleAudit>();
    public DbSet<UserPermissionsProjection> UserPermissionsProjections => Set<UserPermissionsProjection>();
    public DbSet<RolePermissionsProjection> RolePermissionsProjections => Set<RolePermissionsProjection>();

    // Topes de tamaño administrados por PlatformAdmin (D-33). No tenant-owned: fuera del filtro fail-closed.
    public DbSet<UploadSizePolicy> UploadSizePolicies => Set<UploadSizePolicy>();
    public DbSet<UploadSizePolicyAudit> UploadSizePolicyAudits => Set<UploadSizePolicyAudit>();
    public DbSet<FileTypeDefinition> FileTypeDefinitions => Set<FileTypeDefinition>();
    public DbSet<FolderFilePolicy> FolderFilePolicies => Set<FolderFilePolicy>();
    public DbSet<FilePolicyAudit> FilePolicyAudits => Set<FilePolicyAudit>();
    public DbSet<StoragePlatformSettings> StoragePlatformSettings => Set<StoragePlatformSettings>();

    // Política de moderación de contenido (T-20): una fila de plataforma, fuera del filtro fail-closed.
    public DbSet<ContentModerationPolicy> ContentModerationPolicies => Set<ContentModerationPolicy>();
    public DbSet<ContentModerationPolicyAudit> ContentModerationPolicyAudits => Set<ContentModerationPolicyAudit>();

    // F1-10 (PC-04, PC-09): casos de moderación con ticket; de la plataforma, fuera del filtro fail-closed.
    public DbSet<ModerationCase> ModerationCases => Set<ModerationCase>();

    // RateLimit Fase 2 — proyección local de "¿qué PlanCode tiene este tenant hoy?", mantenida por
    // TenantPlanCodeProjectionConsumer.
    public DbSet<TenantPlanCodeProjection> TenantPlanCodeProjections => Set<TenantPlanCodeProjection>();

    // Proyección compartida de asignaciones cliente→staff (kit BuildingBlocks.CustomerVisibility),
    // mantenida por el consumer compartido + la reconciliación. Alimenta el filtro ABAC de visibilidad.
    public DbSet<CustomerAssignmentProjection> CustomerAssignmentProjections => Set<CustomerAssignmentProjection>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
        modelBuilder.ApplyCustomerAssignmentProjection();
        // T-1: "mis clientes" por usuario sin recorrer el tenant (recorte de listados y resúmenes).
        modelBuilder
            .Entity<CustomerAssignmentProjection>()
            .HasIndex(a => new { a.TenantId, a.UserId })
            .IncludeProperties(a => a.CustomerId);
        // Zona de la oficina (kit TenantTimeZones): días del resumen del widget Documents.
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
    /// <see cref="Guid.Empty"/> (0 filas). Jobs de background cross-tenant y el endpoint público
    /// de resolución de ShareLink usan <c>IgnoreQueryFilters()</c> explícito.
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

    /// <summary>Reintentos al fusionar contadores de cuota que chocaron con otra escritura.</summary>
    internal const int MaxQuotaMergeAttempts = 5;

    private const int SqlDeadlockVictim = 1205;

    private static readonly string[] QuotaCounters =
    [
        nameof(TenantStorageLimit.UsedBytes),
        nameof(TenantStorageLimit.ReservedBytes),
        nameof(TenantStorageLimit.HeldFilesSavedSinceNotice),
    ];

    // Deciden si se avisa: si otra réplica los cambió, hay que releer para no avisar dos veces.
    private static readonly string[] AlertMarks =
    [
        nameof(TenantStorageLimit.LastUsageAlertLevel),
        nameof(TenantStorageLimit.HeldFilesNotifiedAtUtc),
    ];

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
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
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: SqlDeadlockVictim })
            {
                throw ConcurrencyConflict(ex);
            }
            // Dos escaneos/subidas en paralelo mueven la cuota del mismo tenant: solo chocan los contadores.
            // Se relee la fila y se aplican encima los mismos incrementos; EF deshace el intento fallido.
            catch (DbUpdateConcurrencyException ex)
                when (attempt < MaxQuotaMergeAttempts && ex.Entries.All(e => e.Entity is TenantStorageLimit))
            {
                foreach (var entry in ex.Entries)
                    await MergeQuotaCountersAsync(entry, ex, cancellationToken);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                throw ConcurrencyConflict(ex);
            }
        }
    }

    // HTTP responde 409; por mensaje, Wolverine reintenta sobre lo nuevo.
    internal static ConflictException ConcurrencyConflict(Exception inner) =>
        new(
            "Persistence.ConcurrencyConflict",
            "The resource was modified by someone else. Reload and try again.",
            inner
        );

    private static async Task MergeQuotaCountersAsync(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry,
        DbUpdateConcurrencyException conflict,
        CancellationToken cancellationToken
    )
    {
        var deltas = QuotaCounters.ToDictionary(
            name => name,
            name => (long)entry.Property(name).CurrentValue! - (long)entry.Property(name).OriginalValue!
        );
        var database =
            await entry.GetDatabaseValuesAsync(cancellationToken)
            ?? throw new InvalidOperationException("Tenant quota row was deleted while it was being updated.");

        // Otro snapshot entró antes: hay que releer para decidir por revisión, no fusionar encima.
        var revision = entry.Property(nameof(TenantStorageLimit.LastEntitlementsRevision));
        if (revision.IsModified && !Equals(database[revision.Metadata.Name], revision.OriginalValue))
            throw ConcurrencyConflict(conflict);
        if (
            AlertMarks
                .Select(name => entry.Property(name))
                .Any(mark => mark.IsModified && !Equals(database[mark.Metadata.Name], mark.OriginalValue))
        )
            throw ConcurrencyConflict(conflict);

        // Cada reserva pasó el chequeo con la fila vieja: juntas no pueden superar el tope.
        var used = (long)database[nameof(TenantStorageLimit.UsedBytes)]!;
        var reserved = (long)database[nameof(TenantStorageLimit.ReservedBytes)]!;
        var reservedDelta = deltas[nameof(TenantStorageLimit.ReservedBytes)];
        var usedDelta = deltas[nameof(TenantStorageLimit.UsedBytes)];
        if (
            reservedDelta > 0
            && used + usedDelta + reserved + reservedDelta > (long)database[nameof(TenantStorageLimit.MaxBytes)]!
        )
            throw new ConflictException(QuotaErrors.ConcurrentExceededCode, QuotaErrors.Exceeded.Message, conflict);

        // Lo que no son contadores se toma de la base salvo que este contexto lo haya cambiado.
        foreach (var property in entry.Properties.Where(p => !QuotaCounters.Contains(p.Metadata.Name)))
        {
            if (!property.IsModified)
                property.CurrentValue = database[property.Metadata.Name];
        }
        entry.OriginalValues.SetValues(database);
        foreach (var (name, delta) in deltas)
        {
            var property = entry.Property(name);
            property.CurrentValue = Math.Max(0, (long)database[name]! + delta);
            property.IsModified = true;
        }
    }
}
