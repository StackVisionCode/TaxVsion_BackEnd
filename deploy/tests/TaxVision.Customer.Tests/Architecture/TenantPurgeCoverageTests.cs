using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Customer.Domain.Audit;
using TaxVision.Customer.Domain.Catalogs;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Purge;
using Wolverine.Runtime;

namespace TaxVision.Customer.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla con TenantId se borra o se conserva a propósito, y el acuse sale al broker.</summary>
public sealed class TenantPurgeCoverageTests(CustomerRoutingHostFactory factory)
    : IClassFixture<CustomerRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new CustomerDbContext(
            new DbContextOptionsBuilder<CustomerDbContext>().UseSqlServer("Server=127.0.0.1,1;Database=unused").Options,
            new NoTenant()
        );
        var covered = CustomerTenantPurgeParticipant
            .PurgedEntities.Concat(CustomerTenantPurgeParticipant.RetainedEntities.Keys)
            .ToHashSet();

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null && !covered.Contains(e.ClrType))
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Audit_log_is_purged_and_catalogs_are_not()
    {
        // La auditoría de la oficina no es una excepción legal fija.
        Assert.Contains(typeof(CustomerAuditLog), CustomerTenantPurgeParticipant.PurgedEntities);
        Assert.DoesNotContain(typeof(Occupation), CustomerTenantPurgeParticipant.PurgedEntities);
        Assert.DoesNotContain(typeof(PrincipalBusinessActivity), CustomerTenantPurgeParticipant.PurgedEntities);
        Assert.Empty(TenantPurgeLegalExceptions.CodesFor(CustomerTenantPurgeParticipant.ServiceName));
    }

    [Fact]
    public void Acknowledgement_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new TenantPurgeStepCompletedIntegrationEvent
        {
            PurgedTenantId = Guid.NewGuid(),
            PurgeRunId = Guid.NewGuid(),
            Service = CustomerTenantPurgeParticipant.ServiceName,
            CompletedAtUtc = DateTime.UtcNow,
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
