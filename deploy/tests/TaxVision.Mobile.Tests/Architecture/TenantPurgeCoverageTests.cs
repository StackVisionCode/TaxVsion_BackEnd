using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Mobile.Domain.Access;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Purge;
using Wolverine.Runtime;

namespace TaxVision.Mobile.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla con TenantId se borra o se conserva a propósito, y el acuse sale al broker.</summary>
public sealed class TenantPurgeCoverageTests(MobileRoutingHostFactory factory) : IClassFixture<MobileRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new MobileDbContext(
            new DbContextOptionsBuilder<MobileDbContext>().UseSqlServer("Server=127.0.0.1,1;Database=unused").Options,
            new NoTenant()
        );
        var covered = MobileTenantPurgeParticipant
            .PurgedEntities.Concat(MobileTenantPurgeParticipant.RetainedEntities.Keys)
            .ToHashSet();

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null && !covered.Contains(e.ClrType))
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Platform_tables_are_not_purged()
    {
        Assert.DoesNotContain(typeof(MobileAppAccessPolicy), MobileTenantPurgeParticipant.PurgedEntities);
        Assert.DoesNotContain(typeof(MobileAppAccessPolicyChange), MobileTenantPurgeParticipant.PurgedEntities);
        Assert.DoesNotContain(typeof(StandardMileageRate), MobileTenantPurgeParticipant.PurgedEntities);
        Assert.Empty(TenantPurgeLegalExceptions.CodesFor(MobileTenantPurgeParticipant.ServiceName));
    }

    [Fact]
    public void Acknowledgement_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new TenantPurgeStepCompletedIntegrationEvent
        {
            PurgedTenantId = Guid.NewGuid(),
            PurgeRunId = Guid.NewGuid(),
            Service = MobileTenantPurgeParticipant.ServiceName,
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
