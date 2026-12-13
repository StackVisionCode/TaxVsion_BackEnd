using BuildingBlocks.Web.Hosting;
using JasperFx;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.SqlServer;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Integration;

/// <summary>
/// CP-13 (D-114) contra el SQL Server real: los mensajes muertos guardados sin caducidad reciben fecha de envío + 30
/// días; en simulación solo se cuentan. Esquema propio por prueba (tabla creada por Wolverine), borrado al terminar.
/// </summary>
public sealed class DeadLetterExpirationBackfillIntegrationTests : IAsyncLifetime
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);
    private readonly string _schema = BuildingBlocksTestDatabase.NewSchema("dlqexp");
    private readonly Guid _old = Guid.NewGuid();
    private readonly Guid _recent = Guid.NewGuid();
    private readonly Guid _alreadySet = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        // Wolverine crea sus tablas con la columna expires y se apaga: su limpieza no corre durante la prueba.
        using var host = await Host.CreateDefaultBuilder()
            .UseWolverine(options =>
            {
                options.ServiceName = "dlq-expiration-backfill-test";
                options.Discovery.DisableConventionalDiscovery();
                options.PersistMessagesWithSqlServer(BuildingBlocksTestDatabase.ConnectionString, _schema);
                options.AutoBuildMessageStorageOnStartup = AutoCreate.CreateOrUpdate;
                options.Durability.Mode = DurabilityMode.Solo;
                options.Durability.DeadLetterQueueExpirationEnabled = true;
            })
            .StartAsync();
        await host.StopAsync();

        await BuildingBlocksTestDatabase.ExecuteAsync(
            $"""
            INSERT INTO [{_schema}].[wolverine_dead_letters] (id, body, message_type, received_at, sent_at, replayable, expires) VALUES
              ('{_old}', 0x00, 'probe', 'local://probe', DATEADD(day, -40, SYSDATETIMEOFFSET()), 0, NULL),
              ('{_recent}', 0x00, 'probe', 'local://probe', DATEADD(day, -5, SYSDATETIMEOFFSET()), 0, NULL),
              ('{_alreadySet}', 0x00, 'probe', 'local://probe', DATEADD(day, -2, SYSDATETIMEOFFSET()), 0, '2099-01-01');
            """
        );
    }

    public Task DisposeAsync() => BuildingBlocksTestDatabase.DropSchemaAsync(_schema);

    private static System.Data.Common.DbDataSource DataSource() =>
        SqlClientFactory.Instance.CreateDataSource(BuildingBlocksTestDatabase.ConnectionString);

    [Fact(Timeout = 120_000)]
    public async Task DryRun_only_counts()
    {
        await using var source = DataSource();

        var result = await DeadLetterExpirationBackfill.RunAsync(source, _schema, Retention, dryRun: true);

        Assert.True(result.TableFound);
        Assert.Equal(2, result.WithoutExpiration);
        Assert.Equal(1, result.PastRetention);
        Assert.Equal(0, result.Updated);
        Assert.Equal(2, await CountAsync("expires IS NULL"));
    }

    [Fact(Timeout = 120_000)]
    public async Task Rows_without_expiration_get_sent_at_plus_retention_and_a_second_run_does_nothing()
    {
        await using var source = DataSource();

        var first = await DeadLetterExpirationBackfill.RunAsync(source, _schema, Retention, dryRun: false);
        var second = await DeadLetterExpirationBackfill.RunAsync(source, _schema, Retention, dryRun: false);

        Assert.Equal(2, first.Updated);
        Assert.Equal(0, second.WithoutExpiration);
        Assert.Equal(0, second.Updated);
        Assert.Equal(0, await CountAsync("expires IS NULL"));
        Assert.Equal(2, await CountAsync("expires = DATEADD(day, 30, sent_at)"));
        // La vieja queda vencida (la borra Wolverine); la reciente vence en el futuro; la que tenía fecha no cambia.
        Assert.Equal(1, await CountAsync($"id = '{_old}' AND expires < SYSDATETIMEOFFSET()"));
        Assert.Equal(1, await CountAsync($"id = '{_recent}' AND expires > SYSDATETIMEOFFSET()"));
        Assert.Equal(1, await CountAsync($"id = '{_alreadySet}' AND expires = '2099-01-01'"));
    }

    [Fact(Timeout = 120_000)]
    public async Task Missing_table_is_skipped()
    {
        await using var source = DataSource();

        var result = await DeadLetterExpirationBackfill.RunAsync(
            source,
            "dlq_no_such_schema",
            Retention,
            dryRun: false
        );

        Assert.False(result.TableFound);
        Assert.Equal(0, result.Updated);
    }

    private Task<int> CountAsync(string where) =>
        BuildingBlocksTestDatabase.CountRowsAsync(_schema, "wolverine_dead_letters", where);
}
