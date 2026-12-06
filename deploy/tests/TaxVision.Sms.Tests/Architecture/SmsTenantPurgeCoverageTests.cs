using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Infrastructure.Persistence;
using TaxVision.Sms.Infrastructure.Persistence.Purge;
using TaxVision.Testing.TenantPurge;
using Wolverine.Runtime;

namespace TaxVision.Sms.Tests.Architecture;

/// <summary>V2-F5-L11: toda tabla de la oficina está en la purga o conservada, y el acuse sale al fanout.</summary>
public sealed class SmsTenantPurgeCoverageTests(SmsRoutingHostFactory factory) : IClassFixture<SmsRoutingHostFactory>
{
    [Fact]
    public void Every_tenant_table_is_purged_or_retained()
    {
        using var db = new SmsDbContext(
            new DbContextOptionsBuilder<SmsDbContext>().UseSqlServer("Server=unused;Database=unused").Options,
            new NoTenant()
        );

        TenantPurgeTestAssertions.EveryTenantEntityIsListed(
            db.Model,
            SmsTenantPurgeParticipant.PurgedEntities,
            SmsTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public void Opt_outs_are_retained_as_a_legal_record()
    {
        Assert.Equal(
            TenantPurgeLegalExceptions.LegalRecords,
            SmsTenantPurgeParticipant.RetainedEntities[typeof(SmsOptOut)]
        );
        Assert.DoesNotContain(typeof(SmsOptOut), SmsTenantPurgeParticipant.PurgedEntities);
        Assert.Equal(
            [TenantPurgeLegalExceptions.LegalRecords],
            TenantPurgeLegalExceptions.CodesFor(SmsTenantPurgeParticipant.ServiceName)
        );
    }

    [Fact]
    public void The_participant_is_registered_with_the_saga_name()
    {
        using var scope = factory.Services.CreateScope();
        var participant = scope.ServiceProvider.GetRequiredService<ITenantPurgeParticipant>();

        Assert.Equal("Sms", participant.Service);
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
            Service = "Sms",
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
