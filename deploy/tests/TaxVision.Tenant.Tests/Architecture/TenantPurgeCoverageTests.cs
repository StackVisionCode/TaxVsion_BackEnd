using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Tenant.Application.Purge;
using TaxVision.Tenant.Domain;
using TaxVision.Tenant.Domain.Purge;
using TaxVision.Tenant.Infrastructure.Persistence;
using TaxVision.Tenant.Infrastructure.Purge;
using Wolverine.Runtime;

namespace TaxVision.Tenant.Tests.Architecture;

/// <summary>
/// V2-F5-L11: toda tabla con TenantId se borra o se conserva a propósito. Tenant es orquestador y participante: su
/// acuse sale solo al broker y vuelve una vez por la cola, sin ruta local que lo cuente dos veces.
/// </summary>
public sealed class TenantPurgeCoverageTests(TenantRoutingHostFactory factory) : IClassFixture<TenantRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new TenantDbContext(
            new DbContextOptionsBuilder<TenantDbContext>().UseSqlServer("Server=127.0.0.1,1;Database=unused").Options,
            new NoTenant()
        );
        var covered = TenantTenantPurgeParticipant
            .PurgedEntities.Concat(TenantTenantPurgeParticipant.RetainedEntities.Keys)
            .ToHashSet();

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null && !covered.Contains(e.ClrType))
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Proof_of_the_purge_is_kept()
    {
        var retained = TenantTenantPurgeParticipant.RetainedEntities.Keys;

        Assert.Contains(typeof(TaxVision.Tenant.Domain.Tenant), retained);
        Assert.Contains(typeof(TenantStatusChange), retained);
        Assert.Contains(typeof(TenantPurgeRun), retained);
        Assert.Contains(typeof(TenantPurgeRunStep), retained);
        Assert.Equal(
            TenantPurgeLegalExceptions.OfficeAuditRecords,
            TenantTenantPurgeParticipant.RetainedEntities[typeof(TaxVision.Tenant.Domain.Compliance.EfinRevealRecord)]
        );
        Assert.Empty(retained.Intersect(TenantTenantPurgeParticipant.PurgedEntities));
        Assert.Contains(TenantTenantPurgeParticipant.ServiceName, TenantPurgeParticipants.Services);
    }

    [Fact]
    public void Acknowledgement_goes_only_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new TenantPurgeStepCompletedIntegrationEvent
        {
            PurgedTenantId = Guid.NewGuid(),
            PurgeRunId = Guid.NewGuid(),
            Service = TenantTenantPurgeParticipant.ServiceName,
            CompletedAtUtc = DateTime.UtcNow,
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(destinations, d => d.StartsWith("local://", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
