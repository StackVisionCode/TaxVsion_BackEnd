using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Wolverine.Runtime;
using Xunit;

namespace TaxVision.Correspondence.Tests.Architecture;

/// <summary>
/// V2-F2-L05: el registro de operador sale a RabbitMQ (fanout taxvision-events) para que Auth lo guarde. Sin su
/// PublishMessage, Wolverine lo descarta en silencio. Se mide sobre el runtime real.
/// </summary>
public sealed class PlatformOperatorAuditRoutingTests(CorrespondenceRoutingHostFactory factory)
    : IClassFixture<CorrespondenceRoutingHostFactory>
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
            SourceService = "Correspondence",
        };

        var destinations = runtime
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .Select(envelope => envelope.Destination?.ToString() ?? string.Empty)
            .ToList();

        Assert.Contains(destinations, d => d.StartsWith("rabbitmq://", StringComparison.OrdinalIgnoreCase));
    }
}
