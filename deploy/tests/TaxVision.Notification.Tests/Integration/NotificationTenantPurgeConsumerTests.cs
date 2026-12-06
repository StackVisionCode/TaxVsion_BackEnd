extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Notification.Tests.Integration;

/// <summary>V2-F5-L11: la purga borra todo lo de la oficina en Notification y deja intacta a la otra.</summary>
public sealed class NotificationTenantPurgeConsumerTests : IAsyncLifetime
{
    private static readonly Guid Target = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private readonly NotificationTempDatabase _database = new("ntfpurge_");

    public async Task InitializeAsync()
    {
        await using var db = _database.NewContext();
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
        Assert.Equal("Notification", ack.Service);
        Assert.Equal(Target, ack.PurgedTenantId);
        Assert.Equal(run, ack.PurgeRunId);
        Assert.Empty(ack.RetainedLegalExceptions);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal(rows.Count(r => r.TenantId == Target), ack.DeletedRecords);
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target));
        await using var db = _database.NewContext();
        var purgedTables = NotificationTenantPurge
            .PurgedEntities.Select(t => db.Model.FindEntityType(t)!.GetTableName()!)
            .ToHashSet();
        Assert.Subset(purgedTables, rows.Where(r => r.TenantId == Target).Select(r => r.Table).ToHashSet());
        Assert.Superset(purgedTables, rows.Where(r => r.TenantId == Target).Select(r => r.Table).ToHashSet());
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
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target));
    }

    private Task<IReadOnlyList<SeededRow>> SeedAsync() =>
        TenantRowsSeeder.SeedAsync(
            _database.ConnectionString,
            [Target, Other],
            logicalForeignKeys: [new("EmailTemplateVersions", "TemplateId", "EmailTemplates")]
        );

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(Guid run, int attempt)
    {
        await using var db = _database.NewContext();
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
            new NotificationTenantPurge(db),
            db,
            TimeProvider.System,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
    }
}
