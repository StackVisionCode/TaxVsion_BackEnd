using System.Linq.Expressions;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Domain;
using BuildingBlocks.EfCore;
using BuildingBlocks.Messaging;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Platform;
using TaxVision.FinancialInsights.Domain.Projections;

namespace TaxVision.FinancialInsights.Infrastructure.Persistence;

public sealed class FinancialInsightsDbContext(
    DbContextOptions<FinancialInsightsDbContext> options,
    ITenantContext tenantContext,
    ISecretProtector? secretProtector = null
) : DbContext(options), IUnitOfWork
{
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<ImportDocument> ImportDocuments => Set<ImportDocument>();
    public DbSet<FinancialMovement> FinancialMovements => Set<FinancialMovement>();
    public DbSet<FinancialMovementChange> FinancialMovementChanges => Set<FinancialMovementChange>();
    public DbSet<MovementExportRecord> MovementExportRecords => Set<MovementExportRecord>();
    public DbSet<AiProcessingReservation> AiProcessingReservations => Set<AiProcessingReservation>();
    public DbSet<UserPermissionsProjection> UserPermissionsProjections => Set<UserPermissionsProjection>();
    public DbSet<RolePermissionsProjection> RolePermissionsProjections => Set<RolePermissionsProjection>();
    public DbSet<TenantEntitlementsProjection> TenantEntitlementsProjections => Set<TenantEntitlementsProjection>();
    public DbSet<TenantDirectoryProjection> TenantDirectoryProjections => Set<TenantDirectoryProjection>();
    public DbSet<CustomerDirectoryProjection> CustomerDirectoryProjections => Set<CustomerDirectoryProjection>();
    public DbSet<AiModelPrice> AiModelPrices => Set<AiModelPrice>();
    public DbSet<OfficeCategory> OfficeCategories => Set<OfficeCategory>();
    public DbSet<OfficeCategoryPolicy> OfficeCategoryPolicies => Set<OfficeCategoryPolicy>();

    // IA-08: ancho de las columnas cifradas del historial (un valor de 500 caracteres cifrado cabe de sobra).
    public const int ProtectedValueMaxLength = 2048;

    // IA-08: con protector, el historial de correcciones se guarda cifrado.
    internal bool EncryptsChangeHistory => secretProtector is not null;

    internal object? ModelProtector => secretProtector;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, FinancialInsightsModelCacheKeyFactory>();

    // Cierra sobre esta instancia: EF cachea el modelo por tipo y una constante externa quedaría congelada.
    private Guid EffectiveTenantId => tenantContext.HasTenant ? tenantContext.TenantId : Guid.Empty;

    public static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: 2601 or 2627 };

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportBatch>(b =>
        {
            b.ToTable("ImportBatches");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => new
            {
                x.TenantId,
                x.CustomerId,
                x.CreatedAtUtc,
            });
            b.Property(x => x.Source).HasConversion<string>().HasMaxLength(16);
            b.HasMany(x => x.Documents).WithOne().HasForeignKey(x => x.BatchId);
            b.Navigation(x => x.Documents).HasField("_documents").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Ignore(x => x.DomainEvents);
        });
        modelBuilder.Entity<ImportDocument>(b =>
        {
            b.ToTable("ImportDocuments");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => new { x.TenantId, x.FileId }).IsUnique();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.FailureReason).HasMaxLength(ImportDocument.MaxFailureReasonLength);
            b.Property(x => x.InstitutionName).HasMaxLength(StatementDetails.MaxInstitutionNameLength);
            b.Property(x => x.AccountLast4).HasMaxLength(StatementDetails.AccountDigitsKept);
            b.Property(x => x.AccountType).HasMaxLength(StatementDetails.MaxAccountTypeLength);
            b.Property(x => x.ContentHash).HasMaxLength(ImportDocument.ContentHashLength);
            b.Property(x => x.ReviewReason).HasMaxLength(ImportDocument.MaxReviewReasonLength);
            b.HasIndex(x => new { x.TenantId, x.ContentHash });
        });
        modelBuilder.Entity<FinancialMovement>(b =>
        {
            b.ToTable("FinancialMovements");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => new
            {
                x.TenantId,
                x.CustomerId,
                x.TransactionDate,
            });
            b.HasIndex(x => new { x.TenantId, x.ImportDocumentId });
            b.Property(x => x.Description).HasMaxLength(FinancialMovement.MaxDescriptionLength);
            b.Property(x => x.Amount).HasPrecision(19, 4);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.Direction).HasMaxLength(8);
            b.Property(x => x.SuggestedCategory).HasMaxLength(FinancialMovement.MaxCategoryLength);
            b.Property(x => x.ReviewStatus).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.Ignore(x => x.RequiresReview);
            // El historial es solo de inserción: no se carga con el movimiento.
            b.HasMany(x => x.Changes).WithOne().HasForeignKey(x => x.MovementId).OnDelete(DeleteBehavior.Restrict);
            b.Navigation(x => x.Changes).HasField("_changes").UsePropertyAccessMode(PropertyAccessMode.Field);
            b.Ignore(x => x.DomainEvents);
        });
        modelBuilder.Entity<FinancialMovementChange>(b =>
        {
            b.ToTable("FinancialMovementChanges");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => new { x.TenantId, x.MovementId });
            b.Property(x => x.Field).HasMaxLength(FinancialMovementChange.MaxFieldLength);
            // IA-08: el dominio sigue cortando a 500; la columna guarda el valor cifrado.
            b.Property(x => x.OldValue).HasMaxLength(ProtectedValueMaxLength);
            b.Property(x => x.NewValue).HasMaxLength(ProtectedValueMaxLength);
            b.Property(x => x.Reason).HasMaxLength(ProtectedValueMaxLength);
            if (secretProtector is not null)
            {
                var converter = new ProtectedTextConverter(secretProtector);
                b.Property(x => x.OldValue).HasConversion(converter);
                b.Property(x => x.NewValue).HasConversion(converter);
                b.Property(x => x.Reason).HasConversion(converter);
            }
        });
        modelBuilder.Entity<MovementExportRecord>(b =>
        {
            b.ToTable("MovementExportRecords");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => new
            {
                x.TenantId,
                x.CustomerId,
                x.ExportedAtUtc,
            });
        });
        modelBuilder.Entity<AiProcessingReservation>(b =>
        {
            b.ToTable("AiProcessingReservations");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.HasIndex(x => new { x.TenantId, x.ImportDocumentId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.MonthStartUtc });
            b.Property(x => x.Model).HasMaxLength(100);
            b.Ignore(x => x.DomainEvents);
        });
        modelBuilder.Entity<UserPermissionsProjection>(b =>
        {
            b.ToTable("UserPermissionsProjections");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique();
            b.Property(x => x.PermissionCodesJson).HasColumnType("nvarchar(max)");
            b.Property(x => x.RoleIdsJson).HasMaxLength(2000);
        });
        modelBuilder.Entity<RolePermissionsProjection>(b =>
        {
            b.ToTable("RolePermissionsProjections");
            b.HasKey(x => x.Id);
            b.Property(x => x.RoleName).HasMaxLength(100);
            b.Property(x => x.PermissionCodesJson).HasColumnType("nvarchar(max)");
        });
        modelBuilder.Entity<TenantEntitlementsProjection>(b =>
        {
            b.ToTable("TenantEntitlementsProjections");
            b.HasKey(x => x.Id);
            b.Property(x => x.PlanCode).HasMaxLength(100);
            b.Property(x => x.UsagePeriodAnchorUtc).HasColumnType("datetime2");
            b.Property(x => x.EnabledModulesJson).HasColumnType("nvarchar(max)");
            b.Ignore(x => x.EnabledModules);
        });
        modelBuilder.Entity<TenantDirectoryProjection>(b =>
        {
            b.ToTable("TenantDirectoryProjections");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.Status).HasMaxLength(32);
        });
        modelBuilder.Entity<CustomerDirectoryProjection>(b =>
        {
            b.ToTable("CustomerDirectoryProjections");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.TenantId, x.CustomerId }).IsUnique();
            b.Property(x => x.DisplayName).HasMaxLength(240);
        });
        // Precio de cada modelo de IA por versión (de plataforma, sin oficina).
        modelBuilder.Entity<AiModelPrice>(b =>
        {
            b.ToTable("AiModelPrices");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Model).HasMaxLength(AiModelPrice.MaxModelLength);
            b.Property(x => x.InputPerMillion).HasPrecision(18, 6);
            b.Property(x => x.OutputPerMillion).HasPrecision(18, 6);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.HasIndex(x => new { x.Model, x.EffectiveFromUtc }).IsUnique();
            b.Ignore(x => x.DomainEvents);
        });
        // Categorías propias de cada oficina; el nombre no se repite dentro de la oficina.
        modelBuilder.Entity<OfficeCategory>(b =>
        {
            b.ToTable("OfficeCategories");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(OfficeCategory.MaxNameLength);
            b.Property(x => x.NormalizedName).HasMaxLength(OfficeCategory.MaxNameLength);
            b.HasIndex(x => new { x.TenantId, x.NormalizedName }).IsUnique();
            b.Ignore(x => x.IsActive);
            b.Ignore(x => x.DomainEvents);
        });
        // Tope de categorías propias por oficina (de plataforma, una fila sembrada con el valor inicial).
        modelBuilder.Entity<OfficeCategoryPolicy>(b =>
        {
            b.ToTable("OfficeCategoryPolicies");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Ignore(x => x.DomainEvents);
            b.HasData(
                new
                {
                    Id = OfficeCategoryPolicy.SingletonId,
                    Limit = OfficeCategoryPolicy.DefaultLimit,
                    UpdatedAtUtc = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc),
                    UpdatedByUserId = (Guid?)null,
                }
            );
        });
        // Visibilidad por asignación (kit compartido con Notes/Tasks).
        modelBuilder.ApplyCustomerAssignmentProjection();
        // Zona de cada oficina (kit compartido): corta el período del cupo de IA.
        modelBuilder.ApplyTenantTimeZoneProjection();

        ApplyFailClosedTenantFilter(modelBuilder);
        // Al final: también cubre las proyecciones y tipos agregados arriba.
        modelBuilder.UseUtcDateTimes();
    }

    // Dos correcciones a la vez sobre la misma fila: la segunda recibe 409 (regla de conflictos de la plataforma).
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConflictException(
                WolverineConflictPolicy.ConcurrencyConflictCode,
                "The record changed while the operation was in progress.",
                ex
            );
        }
    }

    // Red de seguridad: sin tenant en contexto no se ve nada. Los repositorios filtran además por tenant explícito.
    private void ApplyFailClosedTenantFilter(ModelBuilder modelBuilder)
    {
        var tenantAccess = Expression.Property(Expression.Constant(this), nameof(EffectiveTenantId));
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(ITenantOwned).IsAssignableFrom(entityType.ClrType))
                continue;
            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var tenantId = Expression.Property(parameter, nameof(ITenantOwned.TenantId));
            modelBuilder
                .Entity(entityType.ClrType)
                .HasQueryFilter(Expression.Lambda(Expression.Equal(tenantId, tenantAccess), parameter));
        }
    }
}
