extern alias BbTesting;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Tasks.Infrastructure.ClientForms.Retention;
using TaxVision.Tasks.Infrastructure.Persistence;
using TaxVision.Tasks.Infrastructure.Purge;

namespace TaxVision.Tasks.Tests.ClientForms.Integration;

/// <summary>
/// CP-19 (D-41): el consentimiento de un formulario sobrevive a la purga como prueba (aviso, texto y fecha). A los 7
/// años del fin de la cuenta el job quita la IP y el navegador; empieza en simulación.
/// </summary>
public sealed class FormConsentRetentionJobTests : IAsyncLifetime
{
    private readonly TasksTemporaryDatabase _database = new();
    private readonly Guid _expired = Guid.NewGuid();
    private readonly Guid _recent = Guid.NewGuid();
    private readonly Guid _active = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await using (var db = _database.NewContext(Guid.Empty))
            await db.Database.MigrateAsync();
        await new TenantRowSeeder(_database.ConnectionString).SeedAsync([_expired, _recent, _active]);
    }

    public Task DisposeAsync() => _database.DropAsync();

    [Fact(Timeout = 180_000)]
    public async Task Purge_keeps_the_proof_and_the_job_drops_ip_and_browser_after_the_period()
    {
        await PurgeAsync(_expired);
        await PurgeAsync(_recent);
        Assert.NotNull((await RowAsync(_expired)).TenantPurgedAtUtc);
        Assert.Null((await RowAsync(_active)).TenantPurgedAtUtc);
        await using (var db = _database.NewContext(Guid.Empty))
            await db
                .FormConsentRecords.IgnoreQueryFilters()
                .Where(c => c.TenantId == _expired)
                .ExecuteUpdateAsync(s =>
                    s.SetProperty(c => c.TenantPurgedAtUtc, (DateTime?)DateTime.UtcNow.AddYears(-7).AddDays(-1))
                );
        var before = await RowAsync(_expired);
        Assert.NotEqual("", before.ClientIp);
        var job = Job();

        var dryRun = await job.RunAsync(dryRun: true, CancellationToken.None);
        Assert.Equal(1, dryRun.ByTenant.GetValueOrDefault(_expired));
        Assert.Equal(before.ClientIp, (await RowAsync(_expired)).ClientIp);

        var real = await job.RunAsync(dryRun: false, CancellationToken.None);

        Assert.Equal(1, real.ByTenant.GetValueOrDefault(_expired));
        var expired = await RowAsync(_expired);
        Assert.Equal(("", ""), (expired.ClientIp, expired.UserAgent));
        Assert.Equal(
            (before.TextSnapshot, before.NoticeContentHash, before.RecordedAtUtc),
            (expired.TextSnapshot, expired.NoticeContentHash, expired.RecordedAtUtc)
        );
        Assert.NotEqual("", (await RowAsync(_recent)).ClientIp);
        Assert.NotEqual("", (await RowAsync(_active)).UserAgent);
    }

    private sealed record Row(
        string ClientIp,
        string UserAgent,
        DateTime? TenantPurgedAtUtc,
        string TextSnapshot,
        string NoticeContentHash,
        DateTime RecordedAtUtc
    );

    private async Task PurgeAsync(Guid tenant)
    {
        await using var db = _database.NewContext(Guid.Empty);
        await new TasksTenantPurgeParticipant(db).PurgeAsync(tenant, CancellationToken.None);
        await db.SaveChangesAsync();
    }

    private async Task<Row> RowAsync(Guid tenant)
    {
        await using var db = _database.NewContext(Guid.Empty);
        return await db
            .FormConsentRecords.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenant)
            .Select(c => new Row(
                c.ClientIp,
                c.UserAgent,
                c.TenantPurgedAtUtc,
                c.TextSnapshot,
                c.NoticeContentHash,
                c.RecordedAtUtc
            ))
            .SingleAsync();
    }

    private FormConsentRetentionJob Job()
    {
        var services = new ServiceCollection();
        services.AddScoped<TasksDbContext>(_ => _database.NewContext(Guid.Empty));
        services.Configure<FormConsentRetentionOptions>(_ => { });
        var provider = services.BuildServiceProvider();
        return new FormConsentRetentionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptionsMonitor<FormConsentRetentionOptions>>(),
            NullLogger<FormConsentRetentionJob>.Instance
        );
    }
}
