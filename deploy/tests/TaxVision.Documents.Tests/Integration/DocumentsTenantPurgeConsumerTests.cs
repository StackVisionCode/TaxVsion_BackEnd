using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TenantTimeZones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Documents.Application.Purge;
using TaxVision.Documents.Domain.Branding;
using TaxVision.Documents.Domain.Generations;
using TaxVision.Documents.Domain.Offices;
using TaxVision.Documents.Domain.Permissions;
using TaxVision.Documents.Domain.RateLimiting;
using TaxVision.Documents.Domain.ValueObjects;
using TaxVision.Documents.Infrastructure.Persistence;
using TaxVision.Documents.Infrastructure.Purge;
using Wolverine;
using Xunit;

namespace TaxVision.Documents.Tests.Integration;

/// <summary>
/// V2-F5-L11: la purga borra solo la oficina pedida (dos oficinas en la base temporal), conserva los recibos SaaS y de
/// alta (<c>taxoffix_saas_receipts</c>) y acusa en cada pasada.
/// </summary>
public sealed class DocumentsTenantPurgeConsumerTests : IAsyncLifetime
{
    // Por oficina: 1 generación común + 2 recibos retenidos, marca, 1 logo, idioma, zona horaria y 3 proyecciones.
    private const int PurgedPerTenant = 8;
    private const int RetainedPerTenant = 2;

    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await SeedAsync(_target);
        await SeedAsync(_other);
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        foreach (var tenantId in new[] { _target, _other })
        {
            await new DocumentsTenantPurgeParticipant(db).PurgeAsync(tenantId, default);
            await db.DocumentGenerations.IgnoreQueryFilters().Where(g => g.TenantId == tenantId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var bus = new TestMessageContext();

        await RunAsync(_target, bus);

        Assert.Equal(RetainedPerTenant, await CountAsync(_target));
        await using var read = NewContext();
        var kept = await read
            .DocumentGenerations.IgnoreQueryFilters()
            .Where(g => g.TenantId == _target)
            .Select(g => g.DocumentType)
            .ToListAsync();
        Assert.Equal(["OnboardingReceipt", "SaaSReceipt"], kept.Select(t => t.Value).Order());
        Assert.Equal(PurgedPerTenant + RetainedPerTenant, await CountAsync(_other));

        var ack = Assert.Single(Acks(bus));
        Assert.Equal("Documents", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(PurgedPerTenant, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal([TenantPurgeLegalExceptions.TaxOffixSaasReceipts], ack.RetainedLegalExceptions);
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(_target, new TestMessageContext());
        var bus = new TestMessageContext();

        await RunAsync(_target, bus, attempt: 2);

        var ack = Assert.Single(Acks(bus));
        Assert.Equal(0, ack.DeletedRecords);
        Assert.Equal([TenantPurgeLegalExceptions.TaxOffixSaasReceipts], ack.RetainedLegalExceptions);
        Assert.Equal(RetainedPerTenant, await CountAsync(_target));
        Assert.Equal(PurgedPerTenant + RetainedPerTenant, await CountAsync(_other));
    }

    [Fact]
    public async Task Platform_tenant_is_never_purged()
    {
        var bus = new TestMessageContext();

        await RunAsync(PlatformTenant.Id, bus);

        Assert.Empty(Acks(bus));
        Assert.Equal(PurgedPerTenant + RetainedPerTenant, await CountAsync(_target));
    }

    private static async Task RunAsync(Guid tenantId, TestMessageContext bus, int attempt = 1)
    {
        await using var db = NewContext();
        await DocumentsTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = Guid.NewGuid(),
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-120),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new DocumentsTenantPurgeParticipant(db),
            db,
            bus,
            NullLogger<ITenantPurgeParticipant>.Instance,
            CancellationToken.None
        );
    }

    private static IEnumerable<TenantPurgeStepCompletedIntegrationEvent> Acks(TestMessageContext bus) =>
        bus.Published.Select(m => m is Envelope e ? e.Message : m).OfType<TenantPurgeStepCompletedIntegrationEvent>();

    private static DocumentGeneration Generation(Guid tenantId, string type) =>
        DocumentGeneration
            .Request(
                tenantId,
                DocumentType.Create(type).Value,
                TemplateKey.Create("purge.probe.v1").Value,
                1,
                DocumentOutputFormat.Pdf,
                new GenerationOwner("Probe", Guid.NewGuid()),
                "billing",
                1,
                DocumentPriority.High,
                $"purge-{Guid.NewGuid():N}",
                "corr-purge",
                null,
                DateTime.UtcNow
            )
            .Value;

    private static async Task SeedAsync(Guid tenantId)
    {
        var nowUtc = DateTime.UtcNow;
        await using var db = NewContext();
        db.DocumentGenerations.Add(Generation(tenantId, "Invoice"));
        db.DocumentGenerations.Add(Generation(tenantId, "SaaSReceipt"));
        db.DocumentGenerations.Add(Generation(tenantId, "OnboardingReceipt"));
        db.DocumentBrandings.Add(DocumentBranding.Create(tenantId, "Office", null, null, null, nowUtc).Value);
        db.TenantLogoRefs.Add(TenantLogoRef.Create(tenantId, TenantLogoSurface.Crm, nowUtc));
        db.OfficeLanguageRefs.Add(OfficeLanguageRef.Create(tenantId, "en", 1, nowUtc));
        db.Set<TenantTimeZoneProjection>().Add(TenantTimeZoneProjection.Create(tenantId, "Etc/UTC", 1, nowUtc));
        db.AuthzUserPermissionsProjections.Add(
            AuthzUserPermissionsProjection.Create(tenantId, Guid.NewGuid(), 1, ["documents.read"], [])
        );
        db.AuthzRolePermissionsProjections.Add(
            AuthzRolePermissionsProjection.Create(tenantId, Guid.NewGuid(), "Staff", 1, ["documents.read"])
        );
        db.TenantPlanCodeProjections.Add(TenantPlanCodeProjection.Create(tenantId, "enterprise", 1));
        await db.SaveChangesAsync();
    }

    private static async Task<int> CountAsync(Guid tenantId)
    {
        await using var db = NewContext();
        return await db.DocumentGenerations.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.DocumentBrandings.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.TenantLogoRefs.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.OfficeLanguageRefs.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.Set<TenantTimeZoneProjection>().IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.AuthzUserPermissionsProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.AuthzRolePermissionsProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.TenantPlanCodeProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId);
    }

    private static DocumentsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<DocumentsDbContext>()
                .UseSqlServer(DocumentsIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
