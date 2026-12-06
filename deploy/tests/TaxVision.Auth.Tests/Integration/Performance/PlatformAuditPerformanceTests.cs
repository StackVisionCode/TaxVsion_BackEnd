extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Auth.Tests.Integration.Performance;

/// <summary>
/// V2-F9-L02 (PA-F10-03): la auditoría de operadores de la consola con 1 000 000 de filas sintéticas (50 operadores,
/// 10 000 oficinas, ~9,5 años) en una base temporal propia que se borra al terminar la corrida. Mide la primera
/// página con su total, sin filtro y con cada filtro, y una página profunda.
/// </summary>
[Trait("Category", "Performance")]
public sealed class PlatformAuditPerformanceTests : IAsyncLifetime
{
    private const int Rows = 1_000_000;
    private const double BudgetMs = 1_000;
    private static readonly DateTime Newest = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly TemporaryTestDatabase Database = new(
        "auth_perf",
        () =>
            Environment.GetEnvironmentVariable("AUTH_DB_CONNECTION")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("c9f518b8-3374-4abd-a7b6-f0b20cb0877f")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException("Set AUTH_DB_CONNECTION or the Api user-secrets to run this test."),
        connection =>
        {
            using var db = NewContext(connection);
            db.Database.Migrate();
        }
    );

    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 600;
        // Operador i % 50, oficina i % 10 000 (una de cada diez filas sin oficina), 40 acciones, una cada 5 minutos.
        command.CommandText = """
            WITH n AS (
              SELECT TOP (@rows) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i
              FROM sys.all_objects a CROSS JOIN sys.all_objects b CROSS JOIN sys.all_objects c)
            INSERT INTO [PlatformAuditEntries] (
              [Id], [Action], [AfterJson], [BeforeJson], [CorrelationId], [EventId], [IpMasked], [IsSensitiveRead],
              [OccurredAtUtc], [OperatorUserId], [Outcome], [Reason], [RecordedAtUtc], [ResourceId], [ResourceType],
              [SourceService], [TargetTenantId], [TenantId], [TicketId])
            SELECT NEWID(), CONCAT(N'synthetic.action_', i % 40), N'{"status":"Suspended","note":"synthetic"}',
              N'{"status":"Active"}', CONCAT(N'corr-', i), NEWID(), N'10.0.x.x', IIF(i % 7 = 0, 1, 0),
              DATEADD(MINUTE, -5 * i, @newest), CAST(CONCAT('a0000000-0000-0000-0000-', RIGHT(CONCAT('000000000000', i % 50), 12)) AS uniqueidentifier),
              N'Succeeded', N'Synthetic reason for the performance check.', DATEADD(MINUTE, -5 * i, @newest),
              CONCAT(N'resource-', i % 10000), N'Tenant', N'tenant',
              IIF(i % 10 = 0, NULL, CAST(CONCAT('b0000000-0000-0000-0000-', RIGHT(CONCAT('000000000000', i % 10000), 12)) AS uniqueidentifier)),
              @platform, NULL
            FROM n;
            UPDATE STATISTICS [PlatformAuditEntries];
            """;
        command.Parameters.AddWithValue("@rows", Rows);
        command.Parameters.AddWithValue("@newest", Newest);
        command.Parameters.AddWithValue("@platform", PlatformTenant.Id);
        await command.ExecuteNonQueryAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(Timeout = 600_000)]
    public async Task Audit_listing_stays_fast_with_a_million_rows()
    {
        var operatorId = Guid.Parse("a0000000-0000-0000-0000-000000000007");
        var tenantId = Guid.Parse("b0000000-0000-0000-0000-000000000123");
        var scenarios = new (string Name, PlatformAuditFilter Filter, int Page)[]
        {
            ("sin filtro", new(null, null, null, null, null), 1),
            ("sin filtro, página 200", new(null, null, null, null, null), 200),
            ("operador", new(operatorId, null, null, null, null), 1),
            ("oficina", new(null, tenantId, null, null, null), 1),
            ("acción", new(null, null, "synthetic.action_3", null, null), 1),
            ("últimos 30 días", new(null, null, null, Newest.AddDays(-30), Newest), 1),
            ("operador + 30 días", new(operatorId, null, null, Newest.AddDays(-30), Newest), 1),
        };

        await using (var check = NewContext(Database.ConnectionString))
            Assert.Equal(Rows, await check.PlatformAuditEntries.IgnoreQueryFilters().CountAsync());

        var slow = new List<string>();
        foreach (var (name, filter, page) in scenarios)
        {
            var median = await PlatformListTiming.MedianAsync(
                "Auth",
                "GET /auth/platform/audit",
                name,
                async () =>
                {
                    await using var db = NewContext(Database.ConnectionString);
                    var result = await new PlatformAuditReader(db).ListAsync(filter, page, 50, CancellationToken.None);
                    Assert.NotEmpty(result.Items);
                }
            );
            if (median > BudgetMs)
                slow.Add($"{name}: {median:F0} ms");
        }

        Assert.True(slow.Count == 0, "Listados lentos: " + string.Join("; ", slow));
    }

    private static AuthDbContext NewContext(string connection) =>
        new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(connection).Options, new NoTenant());

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
