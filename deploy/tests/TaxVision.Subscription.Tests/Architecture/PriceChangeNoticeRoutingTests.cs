using System.Runtime.CompilerServices;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Wolverine.Runtime;
using Xunit;

namespace TaxVision.Subscription.Tests.Architecture;

// PRC-06: el aviso de cambio de precio sale al fanout taxvision-events, donde lo escucha la cola de Notification.
public sealed class PriceChangeNoticeRoutingTests(SubscriptionRoutingHostFactory factory)
    : IClassFixture<SubscriptionRoutingHostFactory>
{
    [Fact]
    public void The_price_change_notice_is_published_to_the_events_exchange()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = RuntimeHelpers.GetUninitializedObject(typeof(SubscriptionPriceChangeScheduledIntegrationEvent));

        var destinations = runtime
            .RoutingFor(typeof(SubscriptionPriceChangeScheduledIntegrationEvent))
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains("rabbitmq://exchange/taxvision-events", destinations);
    }
}
