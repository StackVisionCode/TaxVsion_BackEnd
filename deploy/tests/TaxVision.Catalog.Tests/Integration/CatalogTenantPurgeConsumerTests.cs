using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Catalog.Application.Purge;
using TaxVision.Catalog.Domain.Categories;
using TaxVision.Catalog.Domain.Items;
using TaxVision.Catalog.Domain.Permissions;
using TaxVision.Catalog.Domain.RateLimiting;
using TaxVision.Catalog.Domain.ValueObjects;
using TaxVision.Catalog.Infrastructure.Persistence;
using TaxVision.Catalog.Infrastructure.Purge;
using Wolverine;

namespace TaxVision.Catalog.Tests.Integration;

/// <summary>V2-F5-L11: la purga borra solo la oficina pedida (con dos oficinas en una base temporal) y acusa en cada pasada.</summary>
public sealed class CatalogTenantPurgeConsumerTests : IAsyncLifetime
{
    private const string ApiUserSecretsId = "c7d4e2b8-1a6f-4d3c-8e29-5b7a1c4f9d63";
    private const string Prefix = "catpurge_";

    // Por oficina: 2 categorías (padre e hija), 1 ítem con 1 atributo y 3 proyecciones.
    private const int RowsPerTenant = 7;

    private readonly string _connectionString;
    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    public CatalogTenantPurgeConsumerTests()
    {
        var baseConnection =
            Environment.GetEnvironmentVariable("CATALOG_DB_CONNECTION")
            ?? new ConfigurationBuilder().AddUserSecrets(ApiUserSecretsId).Build().GetConnectionString("Default")
            ?? throw new InvalidOperationException("Set CATALOG_DB_CONNECTION or the Catalog user-secrets.");
        _connectionString = new SqlConnectionStringBuilder(baseConnection)
        {
            InitialCatalog = $"{Prefix}{Guid.NewGuid():N}"[..(Prefix.Length + 12)],
        }.ConnectionString;
    }

    public async Task InitializeAsync()
    {
        await using (var db = NewContext())
            await db.Database.EnsureCreatedAsync();
        await SeedAsync(_target);
        await SeedAsync(_other);
    }

    public async Task DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var bus = new TestMessageContext();

        await RunAsync(_target, bus);

        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(RowsPerTenant, await CountAsync(_other));

        var ack = Assert.Single(Acks(bus));
        Assert.Equal("Catalog", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(RowsPerTenant, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Empty(ack.RetainedLegalExceptions);
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(_target, new TestMessageContext());
        var bus = new TestMessageContext();

        await RunAsync(_target, bus, attempt: 2);

        var ack = Assert.Single(Acks(bus));
        Assert.Equal(0, ack.DeletedRecords);
        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(RowsPerTenant, await CountAsync(_other));
    }

    [Fact]
    public async Task Platform_tenant_is_never_purged()
    {
        var bus = new TestMessageContext();

        await RunAsync(PlatformTenant.Id, bus);

        Assert.Empty(Acks(bus));
        Assert.Equal(RowsPerTenant, await CountAsync(_target));
    }

    private async Task RunAsync(Guid tenantId, TestMessageContext bus, int attempt = 1)
    {
        await using var db = NewContext();
        await CatalogTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = Guid.NewGuid(),
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-120),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new CatalogTenantPurgeParticipant(db),
            db,
            bus,
            NullLogger<ITenantPurgeParticipant>.Instance,
            CancellationToken.None
        );
    }

    private static IEnumerable<TenantPurgeStepCompletedIntegrationEvent> Acks(TestMessageContext bus) =>
        bus.Published.Select(m => m is Envelope e ? e.Message : m).OfType<TenantPurgeStepCompletedIntegrationEvent>();

    private async Task SeedAsync(Guid tenantId)
    {
        var nowUtc = DateTime.UtcNow;
        var parent = Category.Create(tenantId, Guid.NewGuid(), "Parent", null, null, nowUtc).Value;
        var child = Category.Create(tenantId, Guid.NewGuid(), "Child", null, parent.Id, nowUtc).Value;
        var item = CatalogItem
            .Create(
                tenantId,
                Guid.NewGuid(),
                "Purge probe",
                null,
                null,
                null,
                child.Id,
                ItemKind.Service,
                Money.Create(10m, "USD").Value,
                null,
                null,
                0,
                false,
                null,
                nowUtc
            )
            .Value;
        item.ReplaceAttributes([("color", "blue", null)]);

        await using var db = NewContext();
        db.Categories.Add(parent);
        await db.SaveChangesAsync();
        db.Categories.Add(child);
        db.CatalogItems.Add(item);
        db.UserPermissionsProjections.Add(
            UserPermissionsProjection.Create(tenantId, Guid.NewGuid(), 1, ["catalog.read"], [])
        );
        db.RolePermissionsProjections.Add(
            RolePermissionsProjection.Create(tenantId, Guid.NewGuid(), "Staff", 1, ["catalog.read"])
        );
        db.TenantPlanCodeProjections.Add(TenantPlanCodeProjection.Create(tenantId, "enterprise", 1));
        await db.SaveChangesAsync();
    }

    private async Task<int> CountAsync(Guid tenantId)
    {
        await using var db = NewContext();
        var itemIds = db.CatalogItems.IgnoreQueryFilters().Where(i => i.TenantId == tenantId).Select(i => i.Id);
        return await db.Categories.IgnoreQueryFilters().CountAsync(c => c.TenantId == tenantId)
            + await db.CatalogItems.IgnoreQueryFilters().CountAsync(i => i.TenantId == tenantId)
            + await db.CatalogItemAttributes.CountAsync(a => itemIds.Contains(a.CatalogItemId))
            + await db.UserPermissionsProjections.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenantId)
            + await db.RolePermissionsProjections.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenantId)
            + await db.TenantPlanCodeProjections.IgnoreQueryFilters().CountAsync(p => p.TenantId == tenantId);
    }

    private CatalogDbContext NewContext() =>
        new(new DbContextOptionsBuilder<CatalogDbContext>().UseSqlServer(_connectionString).Options, new NoTenant());

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
