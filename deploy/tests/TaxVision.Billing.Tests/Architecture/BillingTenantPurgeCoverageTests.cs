using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Billing.Infrastructure.Persistence;
using TaxVision.Billing.Infrastructure.Persistence.Purge;
using TaxVision.Testing.TenantPurge;
using Wolverine.Runtime;
using Xunit;

namespace TaxVision.Billing.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla de la oficina está en la purga o conservada, y el acuse sale al fanout.</summary>
public sealed class BillingTenantPurgeCoverageTests(BillingRoutingHostFactory factory)
    : IClassFixture<BillingRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new BillingDbContext(
            new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer("Server=unused;Database=unused").Options,
            new NoTenant()
        );

        TenantPurgeTestAssertions.EveryTenantEntityIsListed(
            db.Model,
            BillingTenantPurgeParticipant.PurgedEntities,
            BillingTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public void Retained_tables_are_the_taxoffix_invoices_legal_exception()
    {
        using var db = new BillingDbContext(
            new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer("Server=unused;Database=unused").Options,
            new NoTenant()
        );
        var exception = Assert.Single(TenantPurgeLegalExceptions.All, e => e.Service == "Billing");
        var retained = TenantPurgeTestAssertions
            .RetainedTables(db.Model, BillingTenantPurgeParticipant.RetainedEntities.Keys)
            .Select(t => t[(t.IndexOf('.') + 1)..])
            .ToHashSet();

        Assert.Equal(TenantPurgeLegalExceptions.TaxOffixInvoices, exception.Code);
        Assert.Equal(exception.Tables.ToHashSet(), retained);
    }

    [Fact]
    public void The_participant_is_registered_with_the_saga_name()
    {
        using var scope = factory.Services.CreateScope();
        var participant = scope.ServiceProvider.GetRequiredService<ITenantPurgeParticipant>();

        Assert.Equal("Billing", participant.Service);
    }

    [Fact]
    public void The_purge_request_has_a_handler_and_the_ack_goes_to_the_events_exchange()
    {
        var runtime = (WolverineRuntime)factory.Services.GetRequiredService<IWolverineRuntime>();
        var ack = new TenantPurgeStepCompletedIntegrationEvent
        {
            TenantId = Guid.NewGuid(),
            PurgedTenantId = Guid.NewGuid(),
            PurgeRunId = Guid.NewGuid(),
            Service = "Billing",
            CompletedAtUtc = DateTime.UtcNow,
        };

        Assert.NotNull(runtime.Handlers.HandlerFor(typeof(TenantPurgeRequestedIntegrationEvent)));
        var destinations = runtime
            .RoutingFor(ack.GetType())
            .RouteForPublish(ack, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();
        Assert.Contains(
            destinations,
            d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase) && d.Contains("taxvision-events")
        );
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
