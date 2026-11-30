using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Infrastructure.Catalog;
using TaxVision.Subscription.Infrastructure.Configuration;
using TaxVision.Subscription.Infrastructure.Persistence;
using TaxVision.Subscription.Infrastructure.Scheduling;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>
/// Anexo de seeds, regla 2 (COM-016): «base vacía + seeders + todas las revisiones = catálogo esperado», contra SQL
/// Server. Con la decisión del dueño (COM-F8-PUB, 2026-11-30) lo esperado es: solo Enterprise a la venta y sin cambios
/// de valor; Pro y Starter con su edición nueva publicada (fuera de la venta); los add-ons nuevos publicados. Una segunda
/// corrida no cambia nada.
/// </summary>
public sealed class CatalogBootstrapEquivalenceTests : IAsyncLifetime
{
    private const string Prefix = "subboot_";

    private readonly string _connectionString = new SqlConnectionStringBuilder(SubscriptionIntegrationDb.Connection)
    {
        InitialCatalog = $"{Prefix}{Guid.NewGuid():N}"[..(Prefix.Length + 12)],
    }.ConnectionString;

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        await db.Database.EnsureCreatedAsync();
        await SubscriptionModuleCatalogSeeder.SeedAsync(
            db,
            new SubscriptionCatalogOptions(),
            NullLogger.Instance,
            CancellationToken.None
        );
        await SubscriptionPlanCatalogSeeder.SeedAsync(db, CancellationToken.None);
        await SubscriptionAddOnCatalogSeeder.SeedAsync(db, CancellationToken.None);
        await SubscriptionSeatPricingSeeder.SeedAsync(db, CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task An_empty_database_ends_with_the_expected_commercial_catalog()
    {
        await Runner().RunAsync(CatalogRevisionCatalog.All, CancellationToken.None);

        await using var db = NewContext();
        var plans = await LoadPlansAsync(db);
        Assert.Equal(["enterprise"], plans.Values.Where(plan => plan.IsOnSale).Select(plan => plan.Code.Value));
        Assert.False(plans["enterprise"].HasDraftEdition);
        foreach (var code in new[] { "pro", "starter" })
        {
            Assert.False(plans[code].HasDraftEdition);
            Assert.True(plans[code].PublishedEditionDefines(CommercialEditionsRevision.MatrixFor(code)!));
        }

        var addOns = await db.AddOnDefinitions.AsNoTracking().Include(d => d.Entitlements).ToListAsync();
        foreach (var item in CommercialAddOnCatalog.All)
            Assert.Equal(AddOnDefinitionStatus.Published, addOns.Single(d => d.Code.Value == item.Code).Status);
        Assert.All(
            addOns.Where(d => d.Code.Value.StartsWith("addon.storage.", StringComparison.Ordinal)),
            pack => Assert.Equal(AddOnDefinitionStatus.Published, pack.Status)
        );

        // El espejo de Mileage que crea el reconciliador ya concede la app del cliente.
        var mileage = await db.Modules.AsNoTracking().SingleAsync(module => module.Code == "mileage");
        var shadow = SubscriptionAddOnCatalogSeeder.BuildModuleShadow(mileage, DateTime.UtcNow);
        Assert.Contains(shadow.Entitlements, e => e.Key.Value == "access.client_mobile" && e.Value == "True");

        // Idempotente: otra corrida no crea ediciones ni add-ons.
        var versions = plans.Values.Sum(plan => plan.Versions.Count);
        await Runner().RunAsync(CatalogRevisionCatalog.All, CancellationToken.None);
        await using var again = NewContext();
        Assert.Equal(versions, (await LoadPlansAsync(again)).Values.Sum(plan => plan.Versions.Count));
        Assert.Equal(addOns.Count, await again.AddOnDefinitions.CountAsync());
    }

    private static async Task<Dictionary<string, SubscriptionPlan>> LoadPlansAsync(SubscriptionDbContext db) =>
        await db
            .Plans.AsNoTracking()
            .Include(plan => plan.Versions)
                .ThenInclude(version => version.Entitlements)
            .ToDictionaryAsync(plan => plan.Code.Value);

    private CatalogRevisionRunner Runner()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ITenantContext, NoTenant>();
        services.AddDbContext<SubscriptionDbContext>(options => options.UseSqlServer(_connectionString));
        services.AddSubscriptionCatalogRevisions();
        services.AddSingleton<IDistributedLockFactory, FakeDistributedLockFactory>();
        services.Configure<SubscriptionOptions>(options => options.DefaultPlanCode = "enterprise");
        services.Configure<SubscriptionCatalogOptions>(_ => { });
        return services.BuildServiceProvider().GetRequiredService<CatalogRevisionRunner>();
    }

    private SubscriptionDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<SubscriptionDbContext>().UseSqlServer(_connectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
