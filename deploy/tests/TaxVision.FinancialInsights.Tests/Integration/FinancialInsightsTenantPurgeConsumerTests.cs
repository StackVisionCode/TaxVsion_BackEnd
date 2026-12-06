using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.FinancialInsights.Application.Purge;
using TaxVision.FinancialInsights.Infrastructure.Persistence;
using TaxVision.FinancialInsights.Infrastructure.Persistence.Purge;
using TaxVision.Testing.TenantPurge;

namespace TaxVision.FinancialInsights.Tests.Integration;

/// <summary>V2-F5-L11: la purga de una oficina contra SQL Server real (base temporal), con dos oficinas.</summary>
public sealed class FinancialInsightsTenantPurgeConsumerTests : IAsyncLifetime
{
    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly List<SeededRow> _seeded = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        await TenantPurgeTestSeeder.CleanupAsync(db, _seeded);
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var ack = await HandleAsync(db, _target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("FinancialInsights", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_target, ack.TenantId);
        Assert.Equal(
            TenantPurgeTestAssertions.PurgeableCount(
                db,
                target,
                FinancialInsightsTenantPurgeParticipant.RetainedEntities.Keys
            ),
            ack.DeletedRecords
        );
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal(Array.Empty<string>(), ack.RetainedLegalExceptions);
        await TenantPurgeTestAssertions.TargetPurgedAndOtherIntactAsync(
            db,
            target,
            other,
            FinancialInsightsTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var first = await HandleAsync(db, _target, attempt: 1);
        var second = await HandleAsync(db, _target, attempt: 2);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.PurgeRunId, second.PurgeRunId);
        Assert.Equal(0, second.DeletedRecords);
        Assert.Equal(first.RetainedLegalExceptions, second.RetainedLegalExceptions);
        await TenantPurgeTestAssertions.TargetPurgedAndOtherIntactAsync(
            db,
            target,
            other,
            FinancialInsightsTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Ignores_the_platform_tenant()
    {
        await using (var seed = FinancialInsightsIntegrationDatabase.NewContext())
            _seeded.AddRange(await TenantPurgeTestSeeder.SeedAsync(seed, PlatformTenant.Id));

        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var ack = await HandleAsync(db, PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var row in _seeded)
            Assert.True(await TenantPurgeTestSeeder.ExistsAsync(db, row), $"{row} was deleted");
    }

    private async Task<(IReadOnlyList<SeededRow> Target, IReadOnlyList<SeededRow> Other)> SeedBothAsync()
    {
        await using var seed = FinancialInsightsIntegrationDatabase.NewContext();
        var target = await TenantPurgeTestSeeder.SeedAsync(seed, _target);
        var other = await TenantPurgeTestSeeder.SeedAsync(seed, _other);
        _seeded.AddRange(target);
        _seeded.AddRange(other);
        return (target, other);
    }

    private static readonly Guid RunId = Guid.NewGuid();

    private static Task<TenantPurgeStepCompletedIntegrationEvent?> HandleAsync(
        FinancialInsightsDbContext db,
        Guid tenantId,
        int attempt
    ) =>
        FinancialInsightsTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = RunId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-400),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new FinancialInsightsTenantPurgeParticipant(db),
            db,
            NullLogger<FinancialInsightsTenantPurgeConsumer>.Instance,
            CancellationToken.None
        );
}
