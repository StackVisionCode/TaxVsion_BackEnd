using System.Linq.Expressions;
using System.Reflection;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Domain;
using BuildingBlocks.Persistence;
using BuildingBlocks.Quotas;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TaxVision.Signature.Domain.Analytics;
using TaxVision.Signature.Domain.Audit;
using TaxVision.Signature.Domain.Categories;
using TaxVision.Signature.Domain.Consents;
using TaxVision.Signature.Domain.Delivery;
using TaxVision.Signature.Domain.Permissions;
using TaxVision.Signature.Domain.Platform;
using TaxVision.Signature.Domain.Profiles;
using TaxVision.Signature.Domain.Projections;
using TaxVision.Signature.Domain.RateLimiting;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Domain.Settings;
using TaxVision.Signature.Domain.Templates;
using TaxVision.Signature.Domain.Validation;

namespace TaxVision.Signature.Infrastructure.Persistence;

public sealed class SignatureDbContext(
    DbContextOptions<SignatureDbContext> options,
    ITenantContext tenantContext,
    ISecretProtector? secretProtector = null
) : DbContext(options), IUnitOfWork
{
    public DbSet<TenantSignatureSettings> TenantSignatureSettings => Set<TenantSignatureSettings>();

    public DbSet<SignatureRequest> SignatureRequests => Set<SignatureRequest>();

    public DbSet<RequestDocument> RequestDocuments => Set<RequestDocument>();

    public DbSet<Signer> Signers => Set<Signer>();

    public DbSet<SignerDocumentView> SignerDocumentViews => Set<SignerDocumentView>();

    public DbSet<SignerDocumentCompletion> SignerDocumentCompletions => Set<SignerDocumentCompletion>();

    public DbSet<SignatureField> SignatureFields => Set<SignatureField>();

    public DbSet<PreparerField> PreparerFields => Set<PreparerField>();

    public DbSet<SignerVerificationChallenge> SignerVerificationChallenges => Set<SignerVerificationChallenge>();

    public DbSet<CustomerEmailProjection> CustomerEmailProjections => Set<CustomerEmailProjection>();

    public DbSet<FileMetadataRef> FileMetadataRefs => Set<FileMetadataRef>();

    public DbSet<SignatureTemplate> SignatureTemplates => Set<SignatureTemplate>();

    public DbSet<TemplateDocument> TemplateDocuments => Set<TemplateDocument>();

    public DbSet<TenantSignatureCategory> SignatureCategories => Set<TenantSignatureCategory>();

    public DbSet<SignatureProfile> SignatureProfiles => Set<SignatureProfile>();

    public DbSet<TemplateSignerSlot> TemplateSignerSlots => Set<TemplateSignerSlot>();

    public DbSet<TemplateField> TemplateFields => Set<TemplateField>();

    public DbSet<TemplatePreparerField> TemplatePreparerFields => Set<TemplatePreparerField>();

    public DbSet<SignatureAnalyticsSnapshot> SignatureAnalyticsSnapshots => Set<SignatureAnalyticsSnapshot>();

    public DbSet<SignatureAnalyticsSealedRequest> SignatureAnalyticsSealedRequests =>
        Set<SignatureAnalyticsSealedRequest>();

    public DbSet<DocumentValidationRecord> DocumentValidationRecords => Set<DocumentValidationRecord>();

    public DbSet<SignedDocumentDelivery> SignedDocumentDeliveries => Set<SignedDocumentDelivery>();

    public DbSet<ConsentEvent> ConsentEvents => Set<ConsentEvent>();

    public DbSet<SignatureAuditEvent> SignatureAuditEvents => Set<SignatureAuditEvent>();

    public DbSet<SignerRoleAuditSnapshot> SignerRoleAuditSnapshots => Set<SignerRoleAuditSnapshot>();

    // RBAC Fase 7 — proyección de AUTORIZACIÓN (perm_v enforcement), distinta de
    // SignerRoleAuditSnapshot de arriba (esa es de auditoría, ver docblock de
    // AuthzUserPermissionsProjection).
    public DbSet<AuthzUserPermissionsProjection> AuthzUserPermissionsProjections =>
        Set<AuthzUserPermissionsProjection>();

    public DbSet<AuthzRolePermissionsProjection> AuthzRolePermissionsProjections =>
        Set<AuthzRolePermissionsProjection>();

    // RateLimit Fase 2 — proyección local de "¿qué PlanCode tiene este tenant hoy?", mantenida por
    // TenantPlanCodeProjectionConsumer (BuildingBlocks.Messaging.SubscriptionIntegrationEvents.
    // TenantEntitlementsChangedIntegrationEvent). Consultada por EfTenantPlanCodeReader.
    public DbSet<TenantPlanCodeProjection> TenantPlanCodeProjections => Set<TenantPlanCodeProjection>();

    // F6 — techos del plan (signature.* de los entitlements) y valores de plataforma (fila única).
    public DbSet<TenantSignatureLimits> TenantSignatureLimits => Set<TenantSignatureLimits>();
    public DbSet<SignaturePlatformSettings> SignaturePlatformSettings => Set<SignaturePlatformSettings>();

    // Interruptor de la cuota de firmas (fila única de plataforma) y su historial.
    public DbSet<TaxVision.Signature.Domain.Quota.SignatureQuotaPolicy> SignatureQuotaPolicies =>
        Set<TaxVision.Signature.Domain.Quota.SignatureQuotaPolicy>();
    public DbSet<TaxVision.Signature.Domain.Quota.SignatureQuotaPolicyChange> SignatureQuotaPolicyChanges =>
        Set<TaxVision.Signature.Domain.Quota.SignatureQuotaPolicyChange>();

    // Fase 3C (certificado) — nombre de la oficina y su logo por superficie para el Certificate of
    // Completion, mantenidas por TenantBrandingProjectionConsumer.
    public DbSet<TenantBrandingRef> TenantBrandingRefs => Set<TenantBrandingRef>();
    public DbSet<TenantLogoRef> TenantLogoRefs => Set<TenantLogoRef>();

    // P2 — proyección compartida de asignaciones cliente→staff (kit BuildingBlocks.CustomerVisibility),
    // mantenida por el consumer compartido + la reconciliación. Alimenta el filtro de visibilidad de solicitudes.
    public DbSet<CustomerAssignmentProjection> CustomerAssignmentProjections => Set<CustomerAssignmentProjection>();

    /// <summary>Claves <c>Idempotency-Key</c> de las escrituras de plataforma (sin oficina; vencen a las 24 h).</summary>
    public DbSet<Idempotency.AdminIdempotencyKey> AdminIdempotencyKeys => Set<Idempotency.AdminIdempotencyKey>();

    /// <summary>
    /// SQL Server devuelve <c>datetime2</c> con <see cref="DateTimeKind.Unspecified"/> y la API lo serializaba
    /// sin "Z": cada cliente tenía que adivinar que era UTC (el detalle de la solicitud mostraba la hora UTC
    /// como local). Todas las columnas de fecha de este servicio son UTC; se marcan al leer.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        builder.Properties<DateTime?>().HaveConversion<UtcNullableDateTimeConverter>();
        base.ConfigureConventions(builder);
    }

    private sealed class UtcDateTimeConverter()
        : ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class UtcNullableDateTimeConverter()
        : ValueConverter<DateTime?, DateTime?>(
            v => v,
            v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v
        );

    // F3-01 (SP-31): con protector, el PTIN/EFIN del preparador se guarda cifrado.
    internal bool EncryptsPreparerIdentifier => secretProtector is not null;

    // El convertidor guarda el protector: un modelo por protector (en el servicio hay uno solo).
    internal object? ModelProtector => secretProtector;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, SignatureModelCacheKeyFactory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());
        if (secretProtector is not null)
            modelBuilder
                .Entity<SignatureRequest>()
                .OwnsOne(
                    request => request.Preparer,
                    preparer =>
                        preparer
                            .Property(p => p.PtinOrEfin)
                            .HasConversion(
                                new ProtectedTextConverter(
                                    secretProtector,
                                    // Un PTIN/EFIN en claro mide como mucho 20; un cifrado siempre más.
                                    stored => stored.Length <= PreparerInfo.MaxIdentifierLength
                                )
                            )
                );
        modelBuilder.ApplyCustomerAssignmentProjection();
        // T-1: "mis clientes" por usuario sin recorrer el tenant (recorte del resumen y los listados).
        modelBuilder
            .Entity<CustomerAssignmentProjection>()
            .HasIndex(a => new { a.TenantId, a.UserId })
            .IncludeProperties(a => a.CustomerId);
        modelBuilder.ApplyTenantTimeZoneProjection();
        // Libro de cuota de signature.requests_per_period (QuotaCounters y QuotaReservations).
        modelBuilder.ApplyQuotaLedger();
        ApplyGlobalTenantFilter(modelBuilder);
        base.OnModelCreating(modelBuilder);
    }

    // Guid.Empty nunca es un tenant válido: sin tenant ambiental (scope de Wolverine, job de
    // background, tiempo de diseño) el filtro compara contra Empty → cero filas, en vez de abrir
    // acceso cross-tenant.
    //
    // Se lee vía `this` y no capturando `tenantContext` en la lambda: EF Core cachea el modelo
    // compilado POR TIPO de DbContext, así que un Expression.Constant sobre el servicio inyectado
    // queda congelado con el ITenantContext del PRIMER SignatureDbContext del proceso y todas las
    // requests siguientes leerían ese tenant viejo. Cerrar sobre `this` sí se reevalúa por instancia.
    private Guid TenantFilterId => tenantContext.HasTenant ? tenantContext.TenantId : Guid.Empty;

    /// <summary>
    /// H-10 — red de seguridad multi-tenant fail-CLOSED sobre las entidades <see cref="ITenantOwned"/>,
    /// igual que los otros 15 servicios. Antes era <c>!HasTenant || e.TenantId == CurrentTenantId</c>:
    /// sin tenant ambiental el filtro no aplicaba y una consulta que olvidara su <c>.Where</c>
    /// devolvía las filas de TODOS los tenants — justo en los scopes (consumers de Wolverine, jobs)
    /// donde el tenant ambiental está vacío y la red hace más falta.
    ///
    /// <para>
    /// El cambio se verificó como sin impacto de comportamiento antes de aplicarlo: de los 35 accesos
    /// a las 10 entidades <c>ITenantOwned</c>, 12 son escrituras (a las que un query filter no aplica)
    /// y las 23 lecturas ya usaban <c>IgnoreQueryFilters()</c> con un <c>TenantId ==</c> explícito. Ni
    /// una sola consulta dependía del comportamiento abierto.
    /// </para>
    /// </summary>
    private void ApplyGlobalTenantFilter(ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(ITenantOwned).IsAssignableFrom(entity.ClrType))
                continue;

            var parameter = Expression.Parameter(entity.ClrType, "e");
            var tenantProperty = Expression.Property(parameter, nameof(ITenantOwned.TenantId));
            var tenantFilterIdProperty =
                typeof(SignatureDbContext).GetProperty(
                    nameof(TenantFilterId),
                    BindingFlags.Instance | BindingFlags.NonPublic
                ) ?? throw new InvalidOperationException("Tenant filter property was not found.");
            var tenantFilterId = Expression.Property(Expression.Constant(this), tenantFilterIdProperty);
            var lambda = Expression.Lambda(Expression.Equal(tenantProperty, tenantFilterId), parameter);

            modelBuilder.Entity(entity.ClrType).HasQueryFilter(lambda);
        }
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await SaveReleasingDefaultProfilesFirstAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConflictException(
                "Persistence.ConcurrencyConflict",
                "The resource was modified by someone else. Reload and try again.",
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

    /// <summary>
    /// SIG-7: EF no ordena los UPDATE por un índice único filtrado. Las firmas que dejan de ser default se escriben
    /// antes, en la misma transacción, para no chocar con UX_SignatureProfiles_OneDefault al mover la marca.
    /// </summary>
    private async Task<int> SaveReleasingDefaultProfilesFirstAsync(CancellationToken ct)
    {
        var leaving = Database.IsRelational() ? ProfilesLeavingDefault() : [];
        if (leaving.Count == 0)
            return await base.SaveChangesAsync(ct);

        if (Database.CurrentTransaction is not null)
        {
            await ReleaseDefaultProfilesAsync(leaving, ct);
            return await base.SaveChangesAsync(ct);
        }

        await using var transaction = await Database.BeginTransactionAsync(ct);
        await ReleaseDefaultProfilesAsync(leaving, ct);
        var saved = await base.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return saved;
    }

    private List<SignatureProfile> ProfilesLeavingDefault() =>
        ChangeTracker
            .Entries<SignatureProfile>()
            .Where(entry =>
                entry.State == EntityState.Modified
                && entry.Property(profile => profile.IsDefault).OriginalValue
                && !entry.Entity.IsDefault
            )
            .Select(entry => entry.Entity)
            .ToList();

    private async Task ReleaseDefaultProfilesAsync(List<SignatureProfile> profiles, CancellationToken ct)
    {
        foreach (var profile in profiles)
            await Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE dbo.SignatureProfiles SET IsDefault = 0 WHERE Id = {profile.Id}",
                ct
            );
    }
}
