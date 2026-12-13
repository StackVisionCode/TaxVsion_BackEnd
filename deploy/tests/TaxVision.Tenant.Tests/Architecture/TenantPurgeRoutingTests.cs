using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Wolverine.Runtime;

namespace TaxVision.Tenant.Tests.Architecture;

/// <summary>
/// V2-F5-L09: los avisos de purga y la solicitud salen al fanout; sin su PublishMessage Wolverine los descarta en
/// silencio. Se mide sobre el runtime real.
/// </summary>
public sealed class TenantPurgeRoutingTests(TenantRoutingHostFactory factory) : IClassFixture<TenantRoutingHostFactory>
{
    public static TheoryData<object> Messages() =>
        new()
        {
            new TenantPurgeNoticeDueIntegrationEvent
            {
                OfficeTenantId = Guid.NewGuid(),
                Stage = TenantPurgeNoticeStages.Upcoming,
                ClosedAtUtc = DateTime.UtcNow,
                ExportWindowEndsAtUtc = DateTime.UtcNow,
                PurgeScheduledAtUtc = DateTime.UtcNow,
            },
            new TenantPurgeRequestedIntegrationEvent
            {
                PurgedTenantId = Guid.NewGuid(),
                PurgeRunId = Guid.NewGuid(),
                Attempt = 1,
                ClosedAtUtc = DateTime.UtcNow,
                RequestedAtUtc = DateTime.UtcNow,
            },
            new TenantPurgeStalledIntegrationEvent
            {
                OfficeTenantId = Guid.NewGuid(),
                PurgeRunId = Guid.NewGuid(),
                Attempts = 3,
                PendingServices = ["Customer"],
                StalledAtUtc = DateTime.UtcNow,
            },
        };

    [Theory]
    [MemberData(nameof(Messages))]
    public void Purge_messages_are_routed_to_the_broker(object message)
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }
}
