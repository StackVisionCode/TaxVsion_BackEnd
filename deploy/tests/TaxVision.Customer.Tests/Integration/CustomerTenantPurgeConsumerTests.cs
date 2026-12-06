extern alias BbTesting;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Customer.Application.Purge;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Purge;

namespace TaxVision.Customer.Tests.Integration;

/// <summary>V2-F5-L11 contra SQL real: la purga borra solo la oficina pedida y un reintento no hace daño.</summary>
public sealed class CustomerTenantPurgeConsumerTests(CustomerTenantPurgeDatabase database)
    : IClassFixture<CustomerTenantPurgeDatabase>
{
    private readonly Guid _runId = Guid.NewGuid();

    [Fact(Timeout = 120_000)]
    public async Task Deletes_only_the_target_tenant()
    {
        var target = database.FirstTarget;

        var ack = await PurgeAsync(target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Customer", ack.Service);
        Assert.Equal(target, ack.PurgedTenantId);
        Assert.Equal(_runId, ack.PurgeRunId);
        Assert.Equal(database.PurgedTables.Count, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Empty(ack.RetainedLegalExceptions);
        await AssertPurgedAsync(target);
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_is_harmless()
    {
        var target = database.SecondTarget;
        await PurgeAsync(target, attempt: 1);

        var retry = await PurgeAsync(target, attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(_runId, retry.PurgeRunId);
        await AssertPurgedAsync(target);
    }

    [Fact(Timeout = 120_000)]
    public async Task Platform_tenant_is_never_purged()
    {
        var ack = await PurgeAsync(PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var table in database.Seeder.Tables)
            Assert.True(await database.Seeder.ExistsAsync(table, PlatformTenant.Id), table);
    }

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(Guid tenant, int attempt)
    {
        await using var db = database.NewContext();
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await CustomerTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenant,
                PurgedTenantId = tenant,
                PurgeRunId = _runId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-91),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new CustomerTenantPurgeParticipant(db),
            db,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    // La otra oficina y la plataforma quedan enteras; de la purgada no queda nada suyo.
    private async Task AssertPurgedAsync(Guid target)
    {
        foreach (var table in database.Seeder.Tables)
        {
            Assert.True(
                await database.Seeder.ExistsAsync(table, database.Other),
                $"{table}: the other office lost its row."
            );
            Assert.True(
                await database.Seeder.ExistsAsync(table, PlatformTenant.Id),
                $"{table}: the platform lost its row."
            );
            Assert.Equal(!database.PurgedTables.Contains(table), await database.Seeder.ExistsAsync(table, target));
        }
    }
}

/// <summary>Base temporal migrada con una fila por tabla para dos oficinas a purgar, otra oficina y la plataforma.</summary>
public sealed class CustomerTenantPurgeDatabase : IAsyncLifetime
{
    private readonly TemporaryTestDatabase _database = new(
        "cus_purge",
        () =>
            Environment.GetEnvironmentVariable("CUSTOMER_DB_CONNECTION")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("8c4e7963-1ddb-441e-af2d-755d58fb86a3")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException(
                "Set CUSTOMER_DB_CONNECTION or the Api user-secrets to run this test."
            ),
        connection =>
        {
            using var db = new CustomerDbContext(
                new DbContextOptionsBuilder<CustomerDbContext>().UseSqlServer(connection).Options,
                new NoTenant()
            );
            db.Database.Migrate();
        }
    );

    public Guid FirstTarget { get; } = Guid.NewGuid();
    public Guid SecondTarget { get; } = Guid.NewGuid();
    public Guid Other { get; } = Guid.NewGuid();
    public TenantRowSeeder Seeder { get; private set; } = null!;
    public HashSet<string> PurgedTables { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Seeder = new TenantRowSeeder(_database.ConnectionString);
        await Seeder.SeedAsync([FirstTarget, SecondTarget, Other, PlatformTenant.Id]);

        await using var db = NewContext();
        // Sin excepciones: toda tabla con TenantId de la oficina se borra.
        PurgedTables = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null)
            .Select(e => e.GetTableName()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public CustomerDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CustomerDbContext>().UseSqlServer(_database.ConnectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
