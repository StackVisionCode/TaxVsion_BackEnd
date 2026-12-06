using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Testing.TenantPurge;
using TaxVision.Wallet.Domain.Wallet;
using TaxVision.Wallet.Infrastructure.Persistence;
using TaxVision.Wallet.Infrastructure.Persistence.Purge;
using Wolverine.Runtime;

namespace TaxVision.Wallet.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla de la oficina está en la purga o conservada, y el acuse sale al fanout.</summary>
public sealed class WalletTenantPurgeCoverageTests(WalletRoutingHostFactory factory)
    : IClassFixture<WalletRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new WalletDbContext(
            new DbContextOptionsBuilder<WalletDbContext>().UseSqlServer("Server=unused;Database=unused").Options,
            new NoTenant()
        );

        TenantPurgeTestAssertions.EveryTenantEntityIsListed(
            db.Model,
            WalletTenantPurgeParticipant.PurgedEntities,
            WalletTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public void Ledger_is_retained_as_a_legal_record()
    {
        Assert.Equal([typeof(LedgerEntry)], WalletTenantPurgeParticipant.RetainedEntities.Keys);
        Assert.Equal(
            TenantPurgeLegalExceptions.LegalRecords,
            WalletTenantPurgeParticipant.RetainedEntities[typeof(LedgerEntry)]
        );
        Assert.Equal(
            [TenantPurgeLegalExceptions.LegalRecords],
            TenantPurgeLegalExceptions.CodesFor(WalletTenantPurgeParticipant.ServiceName)
        );
    }

    [Fact]
    public void The_participant_is_registered_with_the_saga_name()
    {
        using var scope = factory.Services.CreateScope();
        var participant = scope.ServiceProvider.GetRequiredService<ITenantPurgeParticipant>();

        Assert.Equal("Wallet", participant.Service);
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
            Service = "Wallet",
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
