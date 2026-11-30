using System.Net;
using System.Net.Sockets;
using System.Text;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Catalog.PriceMigrations;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;
using TaxVision.Subscription.Infrastructure.Scheduling;
using Wolverine;
using Wolverine.Transports.Tcp;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>
/// PRC-01 de punta a punta contra SQL real (base temporal de las T-INT): un precio nuevo de add-on se guarda como edición
/// 2 con sus tramos, la vista previa y el inicio con token arman la migración, y el job (una oficina por transacción)
/// agenda el precio para la próxima renovación tras el aviso y deja un aviso por oficina en el outbox. Lo pagado no
/// cambia. Los avisos van a un puerto TCP cerrado y quedan en wolverine_outgoing_envelopes del esquema de la prueba.
/// </summary>
public sealed class PriceMigrationIntegrationTests : IAsyncLifetime
{
    private readonly SubscriptionIntegrationDb _office = new();
    private readonly string _schema = SubscriptionWolverineHost.NewSchema("pricemig");
    private IHost _host = null!;
    private AddOnDefinition _definition = null!;
    private Guid _addOnId;

    public async Task InitializeAsync()
    {
        await SeedAsync();
        _host = await StartHostAsync();
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        await using (var db = SubscriptionIntegrationDb.NewContext(_office.TenantId))
        {
            var ids = await db
                .PriceMigrations.Where(m => m.ConceptId == _definition.Id)
                .Select(m => m.Id)
                .ToListAsync();
            await db.PriceMigrations.Where(m => ids.Contains(m.Id)).ExecuteDeleteAsync();
            await db
                .CatalogAuditEntries.Where(e => e.EntityId != null && ids.Contains(e.EntityId.Value))
                .ExecuteDeleteAsync();
        }

        await _office.CleanupAsync();
        await using (var db = SubscriptionIntegrationDb.NewContext(_office.TenantId))
            await db.AddOnDefinitions.Where(d => d.Id == _definition.Id).ExecuteDeleteAsync();
        await SubscriptionWolverineHost.DropSchemaAsync(_schema);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_price_migration_schedules_the_next_renewal_and_announces_it_once()
    {
        var bus = _host.Services.GetRequiredService<IMessageBus>();
        var preview = await bus.InvokeAsync<BuildingBlocks.Results.Result<PriceMigrationPreview>>(
            new PreviewPriceMigrationQuery(PriceConceptKind.AddOn, _definition.Id.ToString(), 30)
        );
        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        Assert.Equal(2, preview.Value.ToEditionVersion);
        var row = Assert.Single(preview.Value.Offices);
        Assert.Equal((2_000L, 3_000L), (row.CurrentAmountCents, row.NewAmountCents));

        var started = await bus.InvokeAsync<BuildingBlocks.Results.Result<Guid>>(
            new StartPriceMigrationCommand(
                PriceConceptKind.AddOn,
                _definition.Id.ToString(),
                30,
                "Yearly price review",
                preview.Value.PreviewToken,
                Guid.NewGuid()
            )
        );
        Assert.True(started.IsSuccess, started.IsFailure ? started.Error.Code : null);

        // Dos pasadas del job: la segunda no duplica nada.
        var job = _host.Services.GetRequiredService<PriceMigrationJob>();
        await job.ProcessOfficeAsync(started.Value, _office.TenantId, cancel: false, "corr-int", default);
        await job.ProcessOfficeAsync(started.Value, _office.TenantId, cancel: false, "corr-int", default);

        await using var db = SubscriptionIntegrationDb.NewContext(_office.TenantId);
        var migration = await db
            .PriceMigrations.AsNoTracking()
            .Include(m => m.Offices)
            .SingleAsync(m => m.Id == started.Value);
        Assert.Equal(SubscriberMigrationStatus.Completed, migration.Status);
        Assert.Equal(SubscriberMigrationOutcome.Scheduled, migration.Offices.Single().Outcome);

        var addOn = await db.TenantAddOns.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == _addOnId);
        Assert.Equal(10m, addOn.UnitPrice.Amount);
        Assert.Equal(migration.ToEditionId, addOn.ScheduledPriceEditionId);
        Assert.Equal(15m, addOn.ScheduledMonthlyAmount);
        Assert.Equal(150m, addOn.ScheduledYearlyAmount);
        Assert.True(addOn.ScheduledPriceAtUtc >= DateTime.UtcNow.AddDays(30));
        Assert.Equal(100m, addOn.ContractedYearlyAmount);

        // El evento viaja con su nombre de cable, no con el nombre CLR.
        var notice = Assert.Single(await WaitForBodiesAsync("subscription.price_change_scheduled.v1", 1));
        Assert.Contains(_office.TenantId.ToString(), notice);
        Assert.Contains("3000", notice);
        Assert.Contains("corr-int", notice);
    }

    // Add-on propio: edición 1 ($10/$100), una oficina con 2 unidades al mes, y después la edición 2 ($15/$150).
    private async Task SeedAsync()
    {
        var nowUtc = DateTime.UtcNow;
        _definition = AddOnDefinition
            .Create(
                AddOnCode.Create($"pm{Guid.NewGuid():N}"[..12]).Value,
                "Price migration test",
                "Price migration test add-on",
                "quota",
                true,
                [BillingCycle.Monthly, BillingCycle.Yearly],
                Guid.Empty,
                nowUtc
            )
            .Value;
        _definition.AddPriceTier(AddOnPriceTier.Create(_definition.Id, BillingCycle.Monthly, 1, null, Usd(10m)).Value);
        _definition.AddPriceTier(AddOnPriceTier.Create(_definition.Id, BillingCycle.Yearly, 1, null, Usd(100m)).Value);
        _definition.Publish(Guid.Empty, nowUtc);
        var addOn = TenantAddOn
            .Purchase(_office.TenantId, _definition, 2, Usd(10m), BillingCycle.Monthly, true, Guid.Empty, nowUtc)
            .Value;
        _addOnId = addOn.Id;

        await using (var db = SubscriptionIntegrationDb.NewContext(_office.TenantId))
        {
            db.AddOnDefinitions.Add(_definition);
            db.TenantAddOns.Add(addOn);
            await db.SaveChangesAsync();
        }

        await using (var db = SubscriptionIntegrationDb.NewContext(_office.TenantId))
        {
            var stored = await new AddOnDefinitionRepository(db).GetByIdForUpdateAsync(_definition.Id);
            Assert.True(stored!.RevisePrices(Usd(15m), Usd(150m), "Repricing", Guid.Empty, nowUtc).Value);
            await db.SaveChangesAsync();
        }
    }

    private Task<IHost> StartHostAsync()
    {
        var closedPort = FreeTcpPort();
        return SubscriptionWolverineHost.StartAsync(
            _schema,
            options =>
            {
                options.Discovery.IncludeType(typeof(PreviewPriceMigrationHandler));
                options.Discovery.IncludeType(typeof(StartPriceMigrationHandler));
                options.Durability.KeepAfterMessageHandling = TimeSpan.FromMinutes(5);
                options
                    .PublishMessage<SubscriptionPriceChangeScheduledIntegrationEvent>()
                    .ToPort(closedPort)
                    .UseDurableOutbox();

                var services = options.Services;
                services.AddScoped<IPriceMigrationRepository, PriceMigrationRepository>();
                services.AddScoped<IPriceHoldingsAcrossTenants, PriceHoldingsAcrossTenants>();
                services.AddScoped<IPriceEditionReads, PriceEditionReads>();
                services.AddScoped<ICatalogAuditLog, CatalogAuditLog>();
                services.AddScoped<PriceMigrationPlanner>();
                services.AddSingleton(sp => new PriceMigrationJob(
                    sp.GetRequiredService<IServiceScopeFactory>(),
                    lockFactory: null!,
                    NullLogger<PriceMigrationJob>.Instance
                ));
            }
        );
    }

    private async Task<IReadOnlyList<string>> WaitForBodiesAsync(string messageType, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        IReadOnlyList<string> bodies = [];
        while (DateTime.UtcNow < deadline)
        {
            bodies = await OutgoingBodiesAsync(messageType);
            if (bodies.Count >= expected)
                return bodies;
            await Task.Delay(250);
        }
        return bodies;
    }

    private async Task<IReadOnlyList<string>> OutgoingBodiesAsync(string messageType)
    {
        await using var connection = new SqlConnection(SubscriptionIntegrationDb.Connection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"IF OBJECT_ID('[{_schema}].[wolverine_outgoing_envelopes]') IS NOT NULL "
            + $"SELECT body FROM [{_schema}].[wolverine_outgoing_envelopes] WHERE message_type LIKE '%{messageType}%'";
        var bodies = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            bodies.Add(Encoding.UTF8.GetString((byte[])reader[0]));
        return bodies;
    }

    private static Money Usd(decimal amount) => Money.Create(amount, "USD").Value;

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
