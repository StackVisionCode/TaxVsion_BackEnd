using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.TenantDomains;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Purge;
using Wolverine.Runtime;

namespace TaxVision.Auth.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla con TenantId se borra o se conserva a propósito, y el acuse sale al broker.</summary>
public sealed class TenantPurgeCoverageTests(AuthRoutingHostFactory factory) : IClassFixture<AuthRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = NewContext();
        var covered = AuthTenantPurgeParticipant
            .PurgedEntities.Concat(AuthTenantPurgeParticipant.RetainedEntities.Keys)
            .ToHashSet();

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null && !covered.Contains(e.ClrType))
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
        Assert.Empty(
            AuthTenantPurgeParticipant.PurgedEntities.Intersect(AuthTenantPurgeParticipant.RetainedEntities.Keys)
        );
    }

    [Fact]
    public void Legal_exceptions_and_office_registry_are_retained()
    {
        var legal = TenantPurgeLegalExceptions
            .All.Where(e => e.Service == AuthTenantPurgeParticipant.ServiceName)
            .SelectMany(e => e.Tables)
            .ToHashSet();
        using var db = NewContext();
        var retainedTables = AuthTenantPurgeParticipant
            .RetainedEntities.Keys.Select(t => db.Model.FindEntityType(t)!.GetTableName())
            .ToHashSet();

        Assert.Subset(retainedTables, legal);
        Assert.Contains(typeof(Tenant), AuthTenantPurgeParticipant.RetainedEntities.Keys);
        Assert.Contains(typeof(TenantDomain), AuthTenantPurgeParticipant.RetainedEntities.Keys);
        Assert.Contains(typeof(PlatformAuditEntry), AuthTenantPurgeParticipant.RetainedEntities.Keys);
        Assert.DoesNotContain(typeof(Tenant), AuthTenantPurgeParticipant.PurgedEntities);
    }

    [Fact]
    public void Acknowledgement_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new TenantPurgeStepCompletedIntegrationEvent
        {
            PurgedTenantId = Guid.NewGuid(),
            PurgeRunId = Guid.NewGuid(),
            Service = AuthTenantPurgeParticipant.ServiceName,
            CompletedAtUtc = DateTime.UtcNow,
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer("Server=127.0.0.1,1;Database=unused").Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
