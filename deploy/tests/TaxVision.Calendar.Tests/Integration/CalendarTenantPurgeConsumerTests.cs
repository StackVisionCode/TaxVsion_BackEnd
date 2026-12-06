extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Calendar.Application.Purge;
using TaxVision.Calendar.Infrastructure.Persistence;
using TaxVision.Calendar.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Calendar.Tests.Integration;

/// <summary>
/// V2-F5-L11 contra SQL real: la purga borra solo la oficina pedida y un reintento no hace daño. Base propia: las
/// filas de relleno no las ve ninguna otra prueba.
/// </summary>
public sealed class CalendarTenantPurgeConsumerTests : IAsyncLifetime
{
    // Sin TenantId: cuelgan de una cita o de una página de reservas de la oficina.
    private static readonly string[] PurgedWithoutTenantId =
    [
        "AppointmentAttendees",
        "BookingPageHeardAboutOptions",
        "BookingPageHosts",
    ];

    private static readonly TemporaryTestDatabase Database = new(
        "cal_purge",
        () =>
            Environment.GetEnvironmentVariable("CALENDAR_DB_CONNECTION")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("b7f4a1d2-9c3e-4a58-8f21-6d0e5b3c74a9")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException(
                "Set CALENDAR_DB_CONNECTION or the Api user-secrets to run this test."
            ),
        connection =>
        {
            using var db = NewContext(connection);
            db.Database.EnsureCreated();
        }
    );

    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _runId = Guid.NewGuid();
    private TenantRowSeeder _seeder = null!;

    public async Task InitializeAsync()
    {
        _seeder = new TenantRowSeeder(Database.ConnectionString, isTenantColumn: (_, column) => column == "TenantId");
        await _seeder.SeedAsync([_target, _other]);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(Timeout = 120_000)]
    public async Task Deletes_only_the_target_tenant()
    {
        var expected = ExpectedPurgedTables();

        var ack = await PurgeAsync(_target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Calendar", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_runId, ack.PurgeRunId);
        Assert.Equal(expected.Count, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Empty(ack.RetainedLegalExceptions);
        await AssertOnlyTargetPurgedAsync(expected);
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_is_harmless()
    {
        var expected = ExpectedPurgedTables();
        await PurgeAsync(_target, attempt: 1);

        var retry = await PurgeAsync(_target, attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(_runId, retry.PurgeRunId);
        await AssertOnlyTargetPurgedAsync(expected);
    }

    [Fact(Timeout = 120_000)]
    public async Task Platform_tenant_is_never_purged()
    {
        var ack = await PurgeAsync(PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var table in _seeder.Tables)
            Assert.True(await _seeder.ExistsAsync(table, _target), table);
    }

    private static CalendarDbContext NewContext(string connection) =>
        new(new DbContextOptionsBuilder<CalendarDbContext>().UseSqlServer(connection).Options, new NoTenant());

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(Guid tenant, int attempt)
    {
        await using var db = NewContext(Database.ConnectionString);
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await CalendarTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenant,
                PurgedTenantId = tenant,
                PurgeRunId = _runId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-91),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new CalendarTenantPurgeParticipant(db),
            db,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    private static HashSet<string> ExpectedPurgedTables()
    {
        using var db = NewContext(Database.ConnectionString);
        return db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null)
            .Select(e => e.GetTableName()!)
            .Concat(PurgedWithoutTenantId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task AssertOnlyTargetPurgedAsync(HashSet<string> purged)
    {
        foreach (var table in _seeder.Tables)
        {
            Assert.True(await _seeder.ExistsAsync(table, _other), $"{table}: the other office lost its row.");
            Assert.Equal(!purged.Contains(table), await _seeder.ExistsAsync(table, _target));
        }
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
