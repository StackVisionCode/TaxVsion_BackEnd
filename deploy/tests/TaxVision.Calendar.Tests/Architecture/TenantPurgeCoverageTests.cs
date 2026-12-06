using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Calendar.Infrastructure.Persistence;
using TaxVision.Calendar.Infrastructure.Purge;
using Wolverine.Runtime;
using Xunit;

namespace TaxVision.Calendar.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla con TenantId se borra o se conserva a propósito, y el acuse sale al broker.</summary>
public sealed class TenantPurgeCoverageTests(CalendarRoutingHostFactory factory)
    : IClassFixture<CalendarRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new CalendarDbContext(
            new DbContextOptionsBuilder<CalendarDbContext>().UseSqlServer("Server=127.0.0.1,1;Database=unused").Options,
            new NoTenant()
        );
        var covered = CalendarTenantPurgeParticipant
            .PurgedEntities.Concat(CalendarTenantPurgeParticipant.RetainedEntities.Keys)
            .ToHashSet();

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null && !covered.Contains(e.ClrType))
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Nothing_is_retained()
    {
        Assert.Empty(CalendarTenantPurgeParticipant.RetainedEntities);
        Assert.Empty(TenantPurgeLegalExceptions.CodesFor(CalendarTenantPurgeParticipant.ServiceName));
    }

    [Fact]
    public void Acknowledgement_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new TenantPurgeStepCompletedIntegrationEvent
        {
            PurgedTenantId = Guid.NewGuid(),
            PurgeRunId = Guid.NewGuid(),
            Service = CalendarTenantPurgeParticipant.ServiceName,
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
