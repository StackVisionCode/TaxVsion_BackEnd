using BuildingBlocks.EfCore;
using BuildingBlocks.Quotas;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace TaxVision.BuildingBlocks.Tests.Integration.Quotas;

/// <summary>Las dos tablas del libro en un esquema propio de la prueba, como las crearía un servicio.</summary>
internal sealed class QuotaLedgerDatabase(string schema)
{
    public string Schema { get; } = schema;

    public QuotaTestDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<QuotaTestDbContext>()
                .UseSqlServer(BuildingBlocksTestDatabase.ConnectionString)
                .ReplaceService<IModelCacheKeyFactory, SchemaModelCacheKeyFactory>()
                .Options,
            Schema
        );

    public async Task CreateAsync()
    {
        await using var db = NewContext();
        await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
    }

    public Task DropAsync() => BuildingBlocksTestDatabase.DropSchemaAsync(Schema);

    public Task<int> CountReservationsAsync(Guid tenantId) =>
        BuildingBlocksTestDatabase.CountAsync(
            $"SELECT COUNT(*) FROM [{Schema}].[QuotaReservations] WHERE TenantId = '{tenantId}'"
        );

    public Task<int> CountCountersAsync(Guid tenantId) =>
        BuildingBlocksTestDatabase.CountAsync(
            $"SELECT COUNT(*) FROM [{Schema}].[QuotaCounters] WHERE TenantId = '{tenantId}'"
        );
}

internal sealed class QuotaTestDbContext(DbContextOptions<QuotaTestDbContext> options, string schema)
    : DbContext(options)
{
    public string Schema { get; } = schema;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyQuotaLedger(Schema);
        modelBuilder.UseUtcDateTimes();
    }
}

/// <summary>Un modelo por esquema: EF cachea el modelo por tipo de contexto.</summary>
internal sealed class SchemaModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        (context.GetType(), (context as QuotaTestDbContext)?.Schema, designTime);
}
