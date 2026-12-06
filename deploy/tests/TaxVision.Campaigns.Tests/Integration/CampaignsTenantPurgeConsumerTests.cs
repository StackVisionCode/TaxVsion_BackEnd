extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Application.Purge;
using TaxVision.Campaigns.Infrastructure.Persistence;
using TaxVision.Campaigns.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Campaigns.Tests.Integration;

/// <summary>
/// V2-F5-L11: la purga borra todo lo de la oficina en Campaigns y deja intacta a la otra. Las bajas de correo
/// (<c>EmailUnsubscribes</c>) quedan: registro legal, decisión del dueño.
/// </summary>
public sealed class CampaignsTenantPurgeConsumerTests : IAsyncLifetime
{
    private static readonly Guid Target = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly IReadOnlySet<string> Kept = new HashSet<string> { "EmailUnsubscribes" };
    private MigrationTestDatabase _database = null!;

    public async Task InitializeAsync()
    {
        _database = new MigrationTestDatabase(CampaignsTestDatabase.ServerConnectionString, "cmppurge");
        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var rows = await SeedAsync();
        var run = Guid.NewGuid();

        var ack = await PurgeAsync(run, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Campaigns", ack.Service);
        Assert.Equal(Target, ack.PurgedTenantId);
        Assert.Equal(run, ack.PurgeRunId);
        Assert.Equal([TenantPurgeLegalExceptions.LegalRecords], ack.RetainedLegalExceptions);
        Assert.Equal(0, ack.DeletedFiles);
        var targetRows = rows.Where(r => r.TenantId == Target).ToList();
        Assert.Equal(targetRows.Count(r => !Kept.Contains(r.Table)), ack.DeletedRecords);
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, Kept));
        await using var db = NewContext();
        var purgedTables = CampaignsTenantPurge
            .PurgedEntities.Select(t => db.Model.FindEntityType(t)!.GetTableName()!)
            .ToHashSet();
        Assert.Equal(
            purgedTables.Order(),
            targetRows.Select(r => r.Table).Where(t => !Kept.Contains(t)).Distinct().Order()
        );
    }

    // Candidata a excepción legal (CAN-SPAM); decide el dueño. Hasta entonces la baja de la oficina no se borra.
    [Fact]
    public async Task Email_unsubscribes_are_kept()
    {
        var rows = await SeedAsync();

        await PurgeAsync(Guid.NewGuid(), attempt: 1);

        var unsubscribe = Assert.Single(rows, r => r.Table == "EmailUnsubscribes" && r.TenantId == Target);
        Assert.True(await TenantRowsSeeder.ExistsAsync(_database.ConnectionString, unsubscribe));
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var rows = await SeedAsync();
        var run = Guid.NewGuid();

        var first = await PurgeAsync(run, attempt: 1);
        var second = await PurgeAsync(run, attempt: 2);

        Assert.True(first!.DeletedRecords > 0);
        Assert.NotNull(second);
        Assert.Equal(run, second.PurgeRunId);
        Assert.Equal(0, second.DeletedRecords);
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, Kept));
    }

    private CampaignsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CampaignsDbContext>().UseSqlServer(_database.ConnectionString).Options,
            new CampaignsTestDatabase.FixedTenant(Guid.Empty)
        );

    private Task<IReadOnlyList<SeededRow>> SeedAsync() =>
        TenantRowsSeeder.SeedAsync(_database.ConnectionString, [Target, Other]);

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(Guid run, int attempt)
    {
        await using var db = NewContext();
        var request = new TenantPurgeRequestedIntegrationEvent
        {
            TenantId = Target,
            PurgedTenantId = Target,
            PurgeRunId = run,
            Attempt = attempt,
            ClosedAtUtc = DateTime.UtcNow.AddDays(-400),
            RequestedAtUtc = DateTime.UtcNow,
        };
        return await TenantPurgeRequestedConsumer.Handle(
            request,
            new CampaignsTenantPurge(db),
            db,
            TimeProvider.System,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
    }
}
