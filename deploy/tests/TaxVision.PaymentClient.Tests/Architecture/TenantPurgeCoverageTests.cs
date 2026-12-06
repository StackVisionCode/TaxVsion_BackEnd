using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.PaymentClient.Domain.Recurring;
using TaxVision.PaymentClient.Domain.TenantPaymentConfigs;
using TaxVision.PaymentClient.Domain.Tenants;
using TaxVision.PaymentClient.Infrastructure.Persistence;
using TaxVision.PaymentClient.Infrastructure.Purge;
using Wolverine.Runtime;

namespace TaxVision.PaymentClient.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla con TenantId se borra o se conserva a propósito, y el acuse sale al broker.</summary>
public sealed class TenantPurgeCoverageTests(PaymentClientRoutingHostFactory factory)
    : IClassFixture<PaymentClientRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new PaymentClientDbContext(
            new DbContextOptionsBuilder<PaymentClientDbContext>()
                .UseSqlServer("Server=127.0.0.1,1;Database=unused")
                .Options,
            new NoTenant()
        );
        var covered = PaymentClientTenantPurgeParticipant
            .PurgedEntities.Concat(PaymentClientTenantPurgeParticipant.RetainedEntities.Keys)
            .ToHashSet();

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null && !covered.Contains(e.ClrType))
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Payment_methods_and_the_office_projection_are_purged()
    {
        // Los métodos tokenizados viven en los recurrentes; se borran solo en local.
        Assert.Contains(typeof(TenantRecurringPayment), PaymentClientTenantPurgeParticipant.PurgedEntities);
        Assert.Contains(typeof(TenantPaymentConfig), PaymentClientTenantPurgeParticipant.PurgedEntities);
        Assert.Contains(typeof(Tenant), PaymentClientTenantPurgeParticipant.PurgedEntities);
        // Solo la auditoría de pagos se conserva (decisión del dueño).
        Assert.Equal(
            [typeof(TaxVision.PaymentClient.Domain.Audit.PaymentAuditEntry)],
            PaymentClientTenantPurgeParticipant.RetainedEntities.Keys
        );
        Assert.Equal(
            [TenantPurgeLegalExceptions.OfficeAuditRecords],
            TenantPurgeLegalExceptions.CodesFor(PaymentClientTenantPurgeParticipant.ServiceName)
        );
    }

    [Fact]
    public void Acknowledgement_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new TenantPurgeStepCompletedIntegrationEvent
        {
            PurgedTenantId = Guid.NewGuid(),
            PurgeRunId = Guid.NewGuid(),
            Service = PaymentClientTenantPurgeParticipant.ServiceName,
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
