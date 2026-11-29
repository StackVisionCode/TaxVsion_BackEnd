using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Wolverine.Runtime;
using Xunit;

namespace TaxVision.Notification.Tests.Architecture;

// PRC-06: la cola notification-events escucha el fanout taxvision-events y el aviso de cambio de precio tiene handler.
public sealed class PriceChangeNoticeRoutingTests(NotificationRoutingHostFactory factory)
    : IClassFixture<NotificationRoutingHostFactory>
{
    [Fact]
    public void The_price_change_notice_has_its_consumer_on_the_events_queue()
    {
        var runtime = (WolverineRuntime)factory.Services.GetRequiredService<IWolverineRuntime>();

        Assert.NotNull(runtime.Handlers.HandlerFor(typeof(SubscriptionPriceChangeScheduledIntegrationEvent)));
        Assert.Contains(
            runtime.Options.Transports.AllEndpoints(),
            endpoint => endpoint.EndpointName == "notification-events" && endpoint.IsListener
        );
    }
}
