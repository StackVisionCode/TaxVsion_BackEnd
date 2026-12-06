using BuildingBlocks.Infrastructure.Hosting;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine.Runtime;
using Xunit;

namespace TaxVision.Mobile.Tests.Architecture;

/// <summary>Mobile anuncia el modo del acceso a la app al arrancar, como los demás servicios, y el aviso llega al fanout.</summary>
public sealed class MobileQuotaModeAnnouncementTests(MobileRoutingHostFactory factory)
    : IClassFixture<MobileRoutingHostFactory>
{
    [Fact]
    public void The_host_registers_the_mobile_mode_source_and_the_startup_announcer()
    {
        using var scope = factory.Services.CreateScope();

        Assert.Contains(
            scope.ServiceProvider.GetServices<IQuotaModeSource>(),
            source => source.GetType().Name == "MobileQuotaModeSource"
        );
        Assert.Contains(factory.Services.GetServices<IHostedService>(), hosted => hosted is QuotaModeAnnouncer);
    }

    [Fact]
    public void The_mode_announcement_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = QuotaEnforcementModeChangedIntegrationEvent.For(
            "access.client_mobile",
            "Mobile",
            QuotaEnforcementModeChangedIntegrationEvent.Enforce,
            DateTime.UtcNow
        );

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(
            destinations,
            d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase) && d.Contains("taxvision-events")
        );
    }
}
