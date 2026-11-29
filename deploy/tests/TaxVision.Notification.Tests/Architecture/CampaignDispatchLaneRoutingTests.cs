using System.Runtime.CompilerServices;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Notification.Application.Common;
using Wolverine;
using Wolverine.Configuration;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Runtime;
using Xunit;
using Xunit.Abstractions;

namespace TaxVision.Notification.Tests.Architecture;

/// <summary>
/// Las unidades de campaña entran por <c>notification-campaigns</c> (Email, Push e InApp), no por
/// <c>notification-events</c> (la cola de OTP y resets), y corren en su propio carril local, separado del de chat.
/// El resultado vuelve a Campaigns por <c>campaigns-results</c>, fuera del fanout. Se mide sobre el runtime real.
/// </summary>
public sealed class CampaignDispatchLaneRoutingTests(NotificationRoutingHostFactory factory, ITestOutputHelper output)
    : IClassFixture<NotificationRoutingHostFactory>
{
    private const string CampaignLane = "notification-campaign-lane";

    [Fact]
    public void Notification_listens_to_the_campaign_queue_for_its_channels_only()
    {
        var transport = Transport();
        var queue = transport.Queues["notification-campaigns"];

        Assert.True(queue.IsListener);
        Assert.Equal(ExchangeType.Direct, transport.Exchanges["campaigns-dispatch"].ExchangeType);
        Assert.Equal(
            ["Email", "InApp", "Push"],
            BindingKeys(transport, "notification-campaigns", "campaigns-dispatch")
        );
    }

    [Fact]
    public void Notification_events_queue_is_not_bound_to_the_campaign_exchange() =>
        Assert.Empty(BindingKeys(Transport(), "notification-events", "campaigns-dispatch"));

    [Fact]
    public void Campaign_queue_is_declared_like_the_events_queue()
    {
        var transport = Transport();

        Assert.Equal(
            Describe(transport.Queues["notification-events"]),
            Describe(transport.Queues["notification-campaigns"])
        );
    }

    [Fact]
    public void Results_go_only_to_the_campaigns_results_exchange()
    {
        var envelope = Assert.Single(Route(Result()));
        output.WriteLine($"result: {envelope.Destination}");

        Assert.Equal("rabbitmq://exchange/campaigns-results", envelope.Destination?.ToString());
    }

    // Notification declara la cola de resultados igual que Campaigns: un resultado publicado antes de que
    // arranque Campaigns espera en su cola.
    [Fact]
    public void Results_queue_is_bound_and_declared_like_a_listener_queue()
    {
        var transport = Transport();

        // Fanout: la clave no cuenta, basta el enlace.
        Assert.Single(BindingKeys(transport, "campaigns-results", "campaigns-results"));
        Assert.Equal(ExchangeType.Fanout, transport.Exchanges["campaigns-results"].ExchangeType);
        Assert.Equal(
            Describe(transport.Queues["notification-events"]),
            Describe(transport.Queues["campaigns-results"])
        );
    }

    // Un mensaje de chat no espera detrás de las unidades de campaña: cada uno tiene su cola local y sus hilos.
    [Fact]
    public void Campaign_units_run_in_their_own_lane_apart_from_chat()
    {
        var tenantId = Guid.NewGuid();
        var campaign = RouteOf(new DispatchCampaignMessage(tenantId, Dispatch("Push")));
        var chat = RouteOf(
            new DispatchChatPush(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                [],
                null,
                DateTime.UtcNow,
                null
            )
        );

        Assert.Equal(CampaignLane, campaign);
        Assert.Equal(NotificationLanes.Bulk, chat);
        AssertLocalQueue(CampaignLane, 4);
        AssertLocalQueue(NotificationLanes.Bulk, 2);
    }

    private string RouteOf(object message)
    {
        using var scope = factory.Services.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        return Assert.Single(bus.PreviewSubscriptions(message)).Destination!.Host;
    }

    private void AssertLocalQueue(string name, int parallelism)
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var queue = runtime
            .Options.Transports.AllEndpoints()
            .SingleOrDefault(e => e.Uri.Scheme == "local" && e.EndpointName == name);

        Assert.NotNull(queue);
        queue.Compile(runtime);
        Assert.Equal(EndpointMode.Durable, queue.Mode);
        Assert.Equal(parallelism, queue.MaxDegreeOfParallelism);
    }

    private List<Envelope> Route(object message) =>
        factory
            .Services.GetRequiredService<IWolverineRuntime>()
            .RoutingFor(message.GetType())
            .RouteForPublish(message, null)
            .ToList();

    private RabbitMqTransport Transport() =>
        factory.Services.GetRequiredService<IWolverineRuntime>().Options.Transports.GetOrCreate<RabbitMqTransport>();

    private static string[] BindingKeys(RabbitMqTransport transport, string queueName, string exchangeName) =>
        transport
            .Queues[queueName]
            .Bindings()
            .Where(binding => binding.ExchangeName == exchangeName)
            .Select(binding => binding.BindingKey ?? string.Empty)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static CampaignDispatchRequestedIntegrationEvent Dispatch(string channel) =>
        new()
        {
            CampaignId = Guid.NewGuid(),
            RunId = Guid.NewGuid(),
            RecipientId = Guid.NewGuid(),
            AttemptNo = 1,
            DispatchId = "d-1",
            Channel = channel,
            ContactRef = "c-1",
        };

    private static CampaignDispatchResultIntegrationEvent Result() =>
        (CampaignDispatchResultIntegrationEvent)
            RuntimeHelpers.GetUninitializedObject(typeof(CampaignDispatchResultIntegrationEvent));

    private static string Describe(RabbitMqQueue queue)
    {
        var arguments = string.Join(
            ";",
            queue.Arguments.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}")
        );
        return $"durable={queue.IsDurable} exclusive={queue.IsExclusive} autoDelete={queue.AutoDelete} "
            + $"type={queue.QueueType} dlq={queue.DeadLetterQueue?.QueueName}/{queue.DeadLetterQueue?.Mode} "
            + $"args=[{arguments}]";
    }
}
