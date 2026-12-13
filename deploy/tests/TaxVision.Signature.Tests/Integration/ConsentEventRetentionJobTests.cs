using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Signature.Domain.Consents;
using TaxVision.Signature.Infrastructure.Persistence;
using TaxVision.Signature.Infrastructure.Purge;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>
/// CP-19 (D-41): el consentimiento de firma sobrevive a la purga como prueba (versión, texto y fecha). A los 7 años del
/// fin de la cuenta el job quita la IP y el navegador; empieza en simulación.
/// </summary>
public sealed class ConsentEventRetentionJobTests : IAsyncLifetime
{
    private const string Text = "I authorize disclosure under §7216.";

    private readonly SignatureTemporaryDatabase _database = new();
    private readonly Guid _expired = Guid.NewGuid();
    private readonly Guid _recent = Guid.NewGuid();
    private readonly Guid _active = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        await using var db = _database.NewContext(Guid.Empty);
        foreach (var tenant in new[] { _expired, _recent, _active })
            db.ConsentEvents.Add(
                ConsentEvent
                    .RecordAcceptance(
                        tenant,
                        Guid.NewGuid(),
                        Guid.NewGuid(),
                        "consent.disclose.v1.en",
                        "en",
                        Text,
                        new string('b', 64),
                        "203.0.113.7",
                        "Mozilla/5.0"
                    )
                    .Value
            );
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => _database.DropAsync();

    [Fact(Timeout = 120_000)]
    public async Task Purge_keeps_the_proof_and_the_job_drops_ip_and_browser_after_the_period()
    {
        await PurgeAsync(_expired);
        await PurgeAsync(_recent);
        Assert.NotNull((await RowAsync(_expired)).TenantPurgedAtUtc);
        Assert.Null((await RowAsync(_active)).TenantPurgedAtUtc);
        await using (var db = _database.NewContext(Guid.Empty))
            await db
                .ConsentEvents.IgnoreQueryFilters()
                .Where(c => c.TenantId == _expired)
                .ExecuteUpdateAsync(s =>
                    s.SetProperty(c => c.TenantPurgedAtUtc, (DateTime?)DateTime.UtcNow.AddYears(-7).AddDays(-1))
                );
        var before = await RowAsync(_expired);
        var job = Job();

        var dryRun = await job.RunAsync(dryRun: true, CancellationToken.None);
        Assert.Equal(1, dryRun.ByTenant.GetValueOrDefault(_expired));
        Assert.Equal("203.0.113.7", (await RowAsync(_expired)).ClientIp);

        var real = await job.RunAsync(dryRun: false, CancellationToken.None);

        Assert.Equal(1, real.ByTenant.GetValueOrDefault(_expired));
        var expired = await RowAsync(_expired);
        Assert.Equal((null, null), (expired.ClientIp, expired.UserAgent));
        Assert.Equal(
            (before.TextVersion, Text, before.TextHash, before.AcceptedAtUtc),
            (expired.TextVersion, expired.TextSnapshot, expired.TextHash, expired.AcceptedAtUtc)
        );
        Assert.Equal("203.0.113.7", (await RowAsync(_recent)).ClientIp);
        Assert.Equal("Mozilla/5.0", (await RowAsync(_active)).UserAgent);
    }

    private async Task PurgeAsync(Guid tenant)
    {
        await using var db = _database.NewContext(Guid.Empty);
        await new SignatureTenantPurgeParticipant(db).PurgeAsync(tenant, CancellationToken.None);
        await db.SaveChangesAsync();
    }

    private async Task<ConsentEvent> RowAsync(Guid tenant)
    {
        await using var db = _database.NewContext(Guid.Empty);
        return await db.ConsentEvents.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.TenantId == tenant);
    }

    private ConsentEventRetentionJob Job()
    {
        var services = new ServiceCollection();
        services.AddScoped<SignatureDbContext>(_ => _database.NewContext(Guid.Empty));
        services.Configure<ConsentEventRetentionOptions>(_ => { });
        var provider = services.BuildServiceProvider();
        return new ConsentEventRetentionJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptionsMonitor<ConsentEventRetentionOptions>>(),
            NullLogger<ConsentEventRetentionJob>.Instance
        );
    }
}
