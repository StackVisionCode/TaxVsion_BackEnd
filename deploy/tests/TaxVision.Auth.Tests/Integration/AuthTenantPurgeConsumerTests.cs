extern alias BbTesting;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Auth.Application.Purge;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Purge;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F5-L11 contra SQL real (base migrada, con el trigger append-only de la auditoría de operadores): la purga borra
/// solo la oficina pedida, conserva el registro de oficinas, sus dominios y las excepciones legales, y un reintento no
/// hace daño.
/// </summary>
public sealed class AuthTenantPurgeConsumerTests(AuthTenantPurgeDatabase database)
    : IClassFixture<AuthTenantPurgeDatabase>
{
    private readonly Guid _runId = Guid.NewGuid();

    [Fact(Timeout = 120_000)]
    public async Task Deletes_only_the_target_tenant()
    {
        var target = database.FirstTarget;

        var ack = await PurgeAsync(target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Auth", ack.Service);
        Assert.Equal(target, ack.PurgedTenantId);
        Assert.Equal(_runId, ack.PurgeRunId);
        Assert.Equal(database.PurgedTables.Count, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal(
            [
                TenantPurgeLegalExceptions.OfficeAuditRecords,
                TenantPurgeLegalExceptions.OperatorAudit,
                TenantPurgeLegalExceptions.SecurityIncidentRegister,
            ],
            ack.RetainedLegalExceptions.Order()
        );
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
        Assert.Equal(3, retry.RetainedLegalExceptions.Count);
        await AssertPurgedAsync(target);
    }

    [Fact(Timeout = 120_000)]
    public async Task Office_without_operator_records_reports_no_exceptions()
    {
        var ack = await PurgeAsync(Guid.NewGuid(), attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal(0, ack.DeletedRecords);
        Assert.Empty(ack.RetainedLegalExceptions);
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
        var ack = await AuthTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenant,
                PurgedTenantId = tenant,
                PurgeRunId = _runId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-91),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new AuthTenantPurgeParticipant(db),
            db,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    // La otra oficina y la plataforma quedan enteras; de la purgada solo queda lo conservado.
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
        foreach (var table in AuthTenantPurgeDatabase.MustKeep)
            Assert.True(await database.Seeder.ExistsAsync(table, target), $"{table} must be kept.");
    }
}

/// <summary>Base temporal migrada con una fila por tabla para dos oficinas a purgar, otra oficina y la plataforma.</summary>
public sealed class AuthTenantPurgeDatabase : IAsyncLifetime
{
    // Excepciones legales, registro de oficinas y su resolución por host.
    public static readonly string[] MustKeep =
    [
        "PlatformAuditEntries",
        "SecurityIncidents",
        "SecurityIncidentOffices",
        "SecurityIncidentNotices",
        "OperatorAttestations",
        "EmergencyAccessGrants",
        "Tenants",
        "TenantDomains",
        "TenantTermsAcceptances",
    ];

    // Columnas que llevan el id de la oficina; las de plataforma la nombran en TargetTenantId/OfficeTenantId.
    private static readonly HashSet<string> TenantColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "TenantId",
        "TargetTenantId",
        "OfficeTenantId",
    };

    // Tablas cuya clave es el id de la oficina.
    private static readonly HashSet<string> KeyedByTenant = new(StringComparer.OrdinalIgnoreCase)
    {
        "Tenants",
        "TenantPlanLimits",
        "TenantMfaPolicies",
    };

    private readonly TemporaryTestDatabase _database = new(
        "auth_purge",
        () =>
            Environment.GetEnvironmentVariable("AUTH_DB_CONNECTION")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("c9f518b8-3374-4abd-a7b6-f0b20cb0877f")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException("Set AUTH_DB_CONNECTION or the Api user-secrets to run this test."),
        connection =>
        {
            using var db = new AuthDbContext(
                new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(connection).Options,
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
        // La migración siembra la fila de la plataforma en Tenants; la siembra la vuelve a crear.
        await using (var connection = new SqlConnection(_database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM [Tenants] WHERE [Id] = @platform;";
            command.Parameters.AddWithValue("@platform", PlatformTenant.Id);
            await command.ExecuteNonQueryAsync();
        }

        Seeder = new TenantRowSeeder(
            _database.ConnectionString,
            isTenantColumn: (table, column) =>
                TenantColumns.Contains(column) || (KeyedByTenant.Contains(table) && column == "Id"),
            links: new Dictionary<string, string>
            {
                ["OnboardingSubdomainReservations.OnboardingId"] = "TenantOnboardings.Id",
            }
        );
        await Seeder.SeedAsync([FirstTarget, SecondTarget, Other, PlatformTenant.Id]);

        await using var db = NewContext();
        PurgedTables = AuthTenantPurgeParticipant
            .PurgedEntities.Select(t => db.Model.FindEntityType(t)!.GetTableName()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(_database.ConnectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
