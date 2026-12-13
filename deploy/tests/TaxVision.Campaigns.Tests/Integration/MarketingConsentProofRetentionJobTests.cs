extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Consent.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Consent;
using TaxVision.Campaigns.Infrastructure.Jobs;
using TaxVision.Campaigns.Infrastructure.Persistence;
using TaxVision.Campaigns.Infrastructure.Persistence.Repositories;
using Xunit;

namespace TaxVision.Campaigns.Tests.Integration;

/// <summary>
/// D-79: la prueba de consentimiento de una oficina purgada se borra al vencer el plazo de la política; la de una
/// oficina activa y la que no venció quedan. Corre sobre una base propia de la prueba.
/// </summary>
public sealed class MarketingConsentProofRetentionJobTests : IAsyncLifetime
{
    private static readonly DateTime Now = DateTime.UtcNow;
    private readonly Guid _purged = Guid.NewGuid();
    private readonly Guid _active = Guid.NewGuid();
    private MigrationTestDatabase _database = null!;

    public async Task InitializeAsync()
    {
        _database = new MigrationTestDatabase(CampaignsTestDatabase.ServerConnectionString, "cmpproof");
        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Dry_run_counts_and_deletes_nothing()
    {
        var (expired, _, _) = await SeedAsync();

        var run = await NewJob().RunAsync(dryRun: true, CancellationToken.None);

        Assert.True(run.DryRun);
        Assert.Equal(1, run.ByTenant[_purged]);
        Assert.True(await ExistsAsync(expired));
    }

    [Fact]
    public async Task Deletes_only_the_expired_proof_of_purged_offices()
    {
        var (expired, recent, active) = await SeedAsync();

        var run = await NewJob().RunAsync(dryRun: false, CancellationToken.None);

        Assert.Equal(1, run.ByTenant[_purged]);
        Assert.False(await ExistsAsync(expired));
        Assert.True(await ExistsAsync(recent));
        Assert.True(await ExistsAsync(active));
    }

    [Fact]
    public async Task The_years_come_from_the_policy()
    {
        var (expired, _, _) = await SeedAsync();
        var policy = MarketingConsentPolicy.CreateDefault(Now);
        Assert.True(policy.ChangePurgedProofRetention(10, "Longer", Guid.NewGuid(), Now).IsSuccess);
        await using (var db = NewContext())
        {
            db.MarketingConsentPolicies.Add(policy);
            await db.SaveChangesAsync();
        }

        var run = await NewJob().RunAsync(dryRun: false, CancellationToken.None);

        Assert.Empty(run.ByTenant);
        Assert.True(await ExistsAsync(expired));
    }

    // Vencida (purgada hace 6 años), reciente (hace 1 año) y de una oficina activa capturada hace 10 años.
    private async Task<(Guid Expired, Guid Recent, Guid Active)> SeedAsync()
    {
        var expired = Consent(_purged, "old@example.com");
        var recent = Consent(_purged, "new@example.com");
        var active = Consent(_active, "live@example.com", Now.AddYears(-10));
        await using (var db = NewContext())
        {
            db.MarketingConsents.AddRange(expired, recent, active);
            await db.SaveChangesAsync();
        }
        await MarkPurgedAsync(expired.Id, Now.AddYears(-6));
        await MarkPurgedAsync(recent.Id, Now.AddYears(-1));
        return (expired.Id, recent.Id, active.Id);
    }

    private static MarketingConsent Consent(Guid tenantId, string email, DateTime? capturedAt = null) =>
        MarketingConsent
            .Record(
                tenantId,
                CampaignChannel.Email,
                email,
                null,
                new ConsentProof(ConsentSource.WebForm, "I agree to receive emails."),
                Guid.NewGuid(),
                capturedAt ?? Now.AddYears(-7)
            )
            .Value;

    private async Task MarkPurgedAsync(Guid id, DateTime purgedAt)
    {
        await using var db = NewContext();
        await db
            .MarketingConsents.IgnoreQueryFilters()
            .Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.TenantPurgedAtUtc, purgedAt));
    }

    private async Task<bool> ExistsAsync(Guid id)
    {
        await using var db = NewContext();
        return await db.MarketingConsents.IgnoreQueryFilters().AnyAsync(c => c.Id == id);
    }

    private MarketingConsentProofRetentionJob NewJob()
    {
        var services = new ServiceCollection()
            .AddScoped(_ => NewContext())
            .AddScoped<IMarketingConsentPolicyRepository, MarketingConsentPolicyRepository>()
            .BuildServiceProvider();
        return new MarketingConsentProofRetentionJob(
            services,
            new StaticOptions(new MarketingConsentProofRetentionOptions()),
            NullLogger<MarketingConsentProofRetentionJob>.Instance
        );
    }

    private CampaignsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CampaignsDbContext>().UseSqlServer(_database.ConnectionString).Options,
            new CampaignsTestDatabase.FixedTenant(Guid.Empty)
        );

    private sealed class StaticOptions(MarketingConsentProofRetentionOptions value)
        : IOptionsMonitor<MarketingConsentProofRetentionOptions>
    {
        public MarketingConsentProofRetentionOptions CurrentValue => value;

        public MarketingConsentProofRetentionOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<MarketingConsentProofRetentionOptions, string?> listener) => null;
    }
}
