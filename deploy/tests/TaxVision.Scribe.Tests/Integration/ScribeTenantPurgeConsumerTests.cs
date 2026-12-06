using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Scribe.Application.Purge;
using TaxVision.Scribe.Infrastructure.Persistence;
using TaxVision.Scribe.Infrastructure.Persistence.Purge;
using TaxVision.Testing.TenantPurge;

namespace TaxVision.Scribe.Tests.Integration;

/// <summary>V2-F5-L11: la purga de una oficina contra SQL Server real (base temporal), con dos oficinas.</summary>
public sealed class ScribeTenantPurgeConsumerTests : IAsyncLifetime
{
    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly List<SeededRow> _seeded = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = ScribeTenantPurgeDatabase.NewContext();
        await TenantPurgeTestSeeder.CleanupAsync(db, _seeded);
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = ScribeTenantPurgeDatabase.NewContext();
        var ack = await HandleAsync(db, _target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Scribe", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_target, ack.TenantId);
        Assert.Equal(
            TenantPurgeTestAssertions.PurgeableCount(db, target, ScribeTenantPurgeParticipant.RetainedEntities.Keys),
            ack.DeletedRecords
        );
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal(Array.Empty<string>(), ack.RetainedLegalExceptions);
        await TenantPurgeTestAssertions.TargetPurgedAndOtherIntactAsync(
            db,
            target,
            other,
            ScribeTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = ScribeTenantPurgeDatabase.NewContext();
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
            ScribeTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Ignores_the_platform_tenant()
    {
        await using (var seed = ScribeTenantPurgeDatabase.NewContext())
            _seeded.AddRange(await TenantPurgeTestSeeder.SeedAsync(seed, PlatformTenant.Id));

        await using var db = ScribeTenantPurgeDatabase.NewContext();
        var ack = await HandleAsync(db, PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var row in _seeded)
            Assert.True(await TenantPurgeTestSeeder.ExistsAsync(db, row), $"{row} was deleted");
    }

    [Fact]
    public async Task System_templates_and_layouts_are_untouched()
    {
        await SeedBothAsync();
        await using (var seed = ScribeTenantPurgeDatabase.NewContext())
        {
            // Filas de sistema: las mismas tablas con TenantId NULL.
            var system = await TenantPurgeTestSeeder.SeedAsync(seed, Guid.NewGuid());
            _seeded.AddRange(system);
            foreach (var row in system.Where(r => SystemScopedTables.Contains(r.Table)))
                await seed.Database.ExecuteSqlRawAsync(
                    $"UPDATE [{row.Schema}].[{row.Table}] SET [TenantId] = NULL WHERE [Id] = {{0}}",
                    row.Key["Id"]
                );
            _systemRows.AddRange(
                system.Where(r =>
                    SystemScopedTables.Contains(r.Table)
                    || r.Table.EndsWith("Versions")
                    || r.Table == "TemplateVariableDefinitions"
                )
            );
        }

        await using var db = ScribeTenantPurgeDatabase.NewContext();
        await HandleAsync(db, _target, attempt: 1);

        Assert.NotEmpty(_systemRows);
        foreach (var row in _systemRows)
            Assert.True(await TenantPurgeTestSeeder.ExistsAsync(db, row), $"System row {row} was deleted");
    }

    private static readonly string[] SystemScopedTables = ["EmailTemplates", "EmailLayouts", "EventTemplateMappings"];
    private readonly List<SeededRow> _systemRows = [];

    private async Task<(IReadOnlyList<SeededRow> Target, IReadOnlyList<SeededRow> Other)> SeedBothAsync()
    {
        await using var seed = ScribeTenantPurgeDatabase.NewContext();
        var target = await TenantPurgeTestSeeder.SeedAsync(seed, _target);
        var other = await TenantPurgeTestSeeder.SeedAsync(seed, _other);
        _seeded.AddRange(target);
        _seeded.AddRange(other);
        return (target, other);
    }

    private static readonly Guid RunId = Guid.NewGuid();

    private static Task<TenantPurgeStepCompletedIntegrationEvent?> HandleAsync(
        ScribeDbContext db,
        Guid tenantId,
        int attempt
    ) =>
        ScribeTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = RunId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-400),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new ScribeTenantPurgeParticipant(db),
            db,
            NullLogger<ScribeTenantPurgeConsumer>.Instance,
            CancellationToken.None
        );
}
