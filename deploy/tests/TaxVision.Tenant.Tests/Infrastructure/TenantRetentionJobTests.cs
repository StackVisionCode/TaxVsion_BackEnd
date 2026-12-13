using BuildingBlocks.Common;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Tenant.Application.Profiles.Abstractions;
using TaxVision.Tenant.Application.Purge;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Domain.Profiles;
using TaxVision.Tenant.Infrastructure.Persistence;
using TaxVision.Tenant.Infrastructure.Persistence.Repositories;
using TaxVision.Tenant.Infrastructure.Retention;
using TaxVision.Tenant.Infrastructure.Scheduling;
using TaxVision.Tenant.Tests.TestSupport;
using TenantEntity = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Infrastructure;

/// <summary>V2-F5-L09: job diario de retención; una oficina por unidad y nada sale con la bandera apagada.</summary>
public sealed class TenantRetentionJobTests
{
    private static readonly DateTime ClosedAt = new(2025, 12, 10, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Operator = Guid.Parse("7a1d2c3b-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
    private const string Reason = "The office asked to close its account.";

    private readonly string _database = Guid.NewGuid().ToString("N");
    private readonly OutboxRecording _outbox = new() { SaveChanges = true };
    private ServiceProvider? _provider;

    [Fact]
    public async Task Publishes_notice_thirty_days_before()
    {
        var closing = await SeedClosedAsync();
        await SeedClosedAsync(ClosedAt.AddDays(10)); // aún fuera de la ventana de aviso
        await SeedOpenAsync();
        var now = closing.AddMonths(12).AddDays(-30);

        var sent = await NewJob(purgeEnabled: true).SweepAsync(batchSize: 1, now, CancellationToken.None);

        Assert.Equal(1, sent);
        var notice = Assert.IsType<TenantPurgeNoticeDueIntegrationEvent>(Assert.Single(_outbox.Flushed));
        Assert.Equal(TenantPurgeNoticeStages.Upcoming, notice.Stage);
        Assert.Equal(closing.AddMonths(12), notice.PurgeScheduledAtUtc);
        Assert.Equal(closing.AddDays(90), notice.ExportWindowEndsAtUtc);
        Assert.Equal(notice.OfficeTenantId, notice.TenantId);

        var again = await NewJob(purgeEnabled: true).SweepAsync(10, now.AddHours(2), CancellationToken.None);
        Assert.Equal(0, again);
    }

    // CP-11: el aviso lleva el correo de contacto de la oficina, para cuando no queda dueño ni administrador.
    [Fact]
    public async Task Notice_carries_the_office_email_as_fallback()
    {
        var closing = await SeedClosedAsync();
        await using (var db = NewContext())
        {
            var tenantId = (await db.Tenants.SingleAsync()).Id;
            var draft = new OfficeProfileDraft(
                null,
                null,
                null,
                null,
                null,
                "office@closed.test",
                null,
                null,
                false,
                null,
                null,
                null,
                null,
                null
            );
            db.OfficeProfiles.Add(OfficeProfile.ImportFromLegacy(tenantId, draft, Operator, closing).Profile!);
            await db.SaveChangesAsync();
        }

        await NewJob(purgeEnabled: true).SweepAsync(10, closing.AddMonths(12).AddDays(-30), CancellationToken.None);

        var notice = Assert.IsType<TenantPurgeNoticeDueIntegrationEvent>(Assert.Single(_outbox.Flushed));
        Assert.Equal("office@closed.test", notice.FallbackEmail);
    }

    [Fact]
    public async Task Nothing_is_published_while_purge_is_disabled()
    {
        var closing = await SeedClosedAsync();

        var sent = await NewJob(purgeEnabled: false).SweepAsync(10, closing.AddMonths(13), CancellationToken.None);

        Assert.Equal(0, sent);
        Assert.Empty(_outbox.Flushed);
        await using var db = NewContext();
        var tenant = await db.Tenants.SingleAsync(t => t.Status == EnumTenantStatus.TenantStatus.Closed);
        Assert.Null(tenant.PurgeRequestedAtUtc);
    }

    [Fact]
    public async Task Due_purge_is_requested_once_and_starts_the_saga()
    {
        var closing = await SeedClosedAsync();
        var purgeAt = closing.AddMonths(12);
        var job = NewJob(purgeEnabled: true);

        await job.SweepAsync(10, purgeAt.AddDays(-30), CancellationToken.None);
        await job.SweepAsync(10, purgeAt.Date.AddHours(1), CancellationToken.None);
        await job.SweepAsync(10, purgeAt.AddHours(1), CancellationToken.None);
        await job.SweepAsync(10, purgeAt.AddHours(2), CancellationToken.None);

        var notices = _outbox.Flushed.OfType<TenantPurgeNoticeDueIntegrationEvent>().Select(n => n.Stage);
        Assert.Equal([TenantPurgeNoticeStages.Upcoming, TenantPurgeNoticeStages.PurgeDay], notices);
        var request = Assert.Single(_outbox.Flushed.OfType<TenantPurgeRequestedIntegrationEvent>());
        Assert.Equal(1, request.Attempt);
        Assert.Equal(closing, request.ClosedAtUtc);

        await using var db = NewContext();
        var run = await db.TenantPurgeRuns.Include(r => r.Steps).SingleAsync();
        Assert.Equal(request.PurgeRunId, run.Id);
        Assert.Equal(request.PurgedTenantId, run.TenantId);
        Assert.Equal(TenantPurgeParticipants.Services.Count, run.Steps.Count);
    }

    private async Task<DateTime> SeedClosedAsync(DateTime? closedAt = null)
    {
        var when = closedAt ?? ClosedAt;
        var tenant = TenantEntity
            .Create("Closed Office", $"c{Guid.NewGuid():N}"[..20], "Etc/UTC", when.AddYears(-1))
            .Value;
        Assert.True(tenant.Close(Reason, null, null, Operator, tenant.Version, when).IsSuccess);
        tenant.ClearDomainEvents();
        await using var db = NewContext();
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
        return when;
    }

    private async Task SeedOpenAsync()
    {
        await using var db = NewContext();
        db.Tenants.Add(TenantEntity.Create("Open Office", "open-office", "Etc/UTC", ClosedAt).Value);
        await db.SaveChangesAsync();
    }

    // Scope propio por uso; el DbContext lo libera quien lo pide.
    private TenantDbContext NewContext() =>
        Provider().CreateScope().ServiceProvider.GetRequiredService<TenantDbContext>();

    private ServiceProvider Provider()
    {
        if (_provider is not null)
            return _provider;

        var services = new ServiceCollection()
            .AddSingleton<ICorrelationContext, NoopCorrelationContext>()
            .AddSingleton<ITenantContext, NoTenantContext>()
            .AddScoped<ITenantRepository, TenantRepository>()
            .AddScoped<ITenantPurgeRunRepository, TenantPurgeRunRepository>()
            .AddScoped<ITenantRetentionCandidates, TenantRetentionCandidates>()
            .AddScoped<IOfficeProfileRepository, OfficeProfileRepository>()
            .AddDbContext<TenantDbContext>(db =>
                db.UseInMemoryDatabase(_database)
                    .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            );
        RecordingTenantOutbox.AddTo(services, _outbox);
        return _provider = services.BuildServiceProvider();
    }

    private TenantRetentionJob NewJob(bool purgeEnabled) =>
        new(
            Provider().GetRequiredService<IServiceScopeFactory>(),
            new NoLock(),
            Options.Create(new TenantRetentionOptions()),
            Options.Create(new TenantPurgeOptions { Enabled = purgeEnabled }),
            NullLogger<TenantRetentionJob>.Instance
        );

    private sealed class NoLock : IDistributedLockFactory
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default) =>
            throw new NotSupportedException("SweepAsync runs without the lock in these tests.");
    }

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
