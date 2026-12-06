using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Wolverine.Runtime;

namespace TaxVision.Customer.Tests.Architecture;

/// <summary>
/// V2-F5-L06: la lectura sensible del operador sale a RabbitMQ (fanout taxvision-events) para que Auth la guarde. Sin
/// su PublishMessage, Wolverine la descarta en silencio. Se mide sobre el runtime real.
/// </summary>
public sealed class PlatformOperatorAuditRoutingTests(CustomerRoutingHostFactory factory)
    : IClassFixture<CustomerRoutingHostFactory>
{
    [Fact]
    public void Operator_audit_is_routed_to_the_broker()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var message = new PlatformOperatorActionRecordedIntegrationEvent
        {
            OperatorUserId = Guid.NewGuid(),
            Action = "routing.check",
            ResourceType = "Routing",
            ResourceId = "check",
            Outcome = PlatformOperatorActionOutcomes.Succeeded,
            SourceService = "Customer",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }
}
