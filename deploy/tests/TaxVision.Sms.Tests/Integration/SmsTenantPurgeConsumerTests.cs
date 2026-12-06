using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Sms.Application.Purge;
using TaxVision.Sms.Infrastructure.Persistence;
using TaxVision.Sms.Infrastructure.Persistence.Purge;
using TaxVision.Testing.TenantPurge;

namespace TaxVision.Sms.Tests.Integration;

/// <summary>V2-F5-L11: la purga de una oficina contra SQL Server real (base temporal), con dos oficinas.</summary>
public sealed class SmsTenantPurgeConsumerTests : IAsyncLifetime
{
    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly List<SeededRow> _seeded = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await TenantPurgeTestSeeder.CleanupAsync(db, _seeded);
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = NewContext();
        var ack = await HandleAsync(db, _target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Sms", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_target, ack.TenantId);
        Assert.Equal(
            TenantPurgeTestAssertions.PurgeableCount(db, target, SmsTenantPurgeParticipant.RetainedEntities.Keys),
            ack.DeletedRecords
        );
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal([TenantPurgeLegalExceptions.LegalRecords], ack.RetainedLegalExceptions);
        await TenantPurgeTestAssertions.TargetPurgedAndOtherIntactAsync(
            db,
            target,
            other,
            SmsTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = NewContext();
        var first = await HandleAsync(db, _target, attempt: 1);
        var second = await HandleAsync(db, _target, attempt: 2);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.PurgeRunId, second.PurgeRunId);
        Assert.Equal(0, second.DeletedRecords);
        await TenantPurgeTestAssertions.TargetPurgedAndOtherIntactAsync(
            db,
            target,
            other,
            SmsTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Opt_outs_are_kept_as_a_legal_exception_candidate()
    {
        await SeedBothAsync();

        await using var db = NewContext();
        await HandleAsync(db, _target, attempt: 1);

        Assert.Equal(1, await db.SmsOptOuts.IgnoreQueryFilters().CountAsync(o => o.TenantId == _target));
    }

    [Fact]
    public async Task Ignores_the_platform_tenant()
    {
        await using (var seed = NewContext())
            _seeded.AddRange(await TenantPurgeTestSeeder.SeedAsync(seed, PlatformTenant.Id));

        await using var db = NewContext();
        var ack = await HandleAsync(db, PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var row in _seeded)
            Assert.True(await TenantPurgeTestSeeder.ExistsAsync(db, row), $"{row} was deleted");
    }

    private async Task<(IReadOnlyList<SeededRow> Target, IReadOnlyList<SeededRow> Other)> SeedBothAsync()
    {
        await using var seed = NewContext();
        var target = await TenantPurgeTestSeeder.SeedAsync(seed, _target);
        var other = await TenantPurgeTestSeeder.SeedAsync(seed, _other);
        _seeded.AddRange(target);
        _seeded.AddRange(other);
        return (target, other);
    }

    private static Task<TenantPurgeStepCompletedIntegrationEvent?> HandleAsync(
        SmsDbContext db,
        Guid tenantId,
        int attempt
    ) =>
        SmsTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = RunId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-400),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new SmsTenantPurgeParticipant(db),
            db,
            NullLogger<SmsTenantPurgeConsumer>.Instance,
            CancellationToken.None
        );

    private static readonly Guid RunId = Guid.NewGuid();

    private static SmsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<SmsDbContext>().UseSqlServer(SmsIntegrationDatabase.ConnectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
