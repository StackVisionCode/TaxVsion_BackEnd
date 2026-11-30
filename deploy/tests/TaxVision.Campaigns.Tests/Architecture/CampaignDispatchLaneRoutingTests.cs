using System.Runtime.CompilerServices;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Runtime;
using Xunit.Abstractions;

namespace TaxVision.Campaigns.Tests.Architecture;

/// <summary>
/// Cada unidad de campaña sale por su exchange propio a la cola de su canal, nunca al fanout
/// <c>taxvision-events</c> (que la copia a todas las colas, la de OTP incluida). Los resultados vuelven por
/// <c>campaigns-results</c>. Se mide sobre el runtime real, no sobre el texto de Program.cs.
/// </summary>
public sealed class CampaignDispatchLaneRoutingTests(CampaignsRoutingHostFactory factory, ITestOutputHelper output)
    : IClassFixture<CampaignsRoutingHostFactory>
{
    [Theory]
    [InlineData("Email")]
    [InlineData("Push")]
    [InlineData("InApp")]
    [InlineData("Sms")]
    public void Dispatch_units_go_to_the_campaigns_dispatch_exchange_keyed_by_channel(string channel)
    {
        var envelope = Assert.Single(Route(Dispatch(channel)));
        var destination = envelope.Destination?.ToString() ?? string.Empty;
        output.WriteLine($"{channel}: {destination} topic={envelope.TopicName}");

        Assert.Contains("campaigns-dispatch", destination, StringComparison.Ordinal);
        Assert.DoesNotContain("taxvision-events", destination, StringComparison.Ordinal);
        Assert.Equal(channel, envelope.TopicName);
    }

    [Fact]
    public void Dispatch_exchange_is_direct_and_binds_each_channel_to_its_lane()
    {
        var transport = Transport();

        Assert.Equal(ExchangeType.Direct, transport.Exchanges["campaigns-dispatch"].ExchangeType);
        Assert.Equal(
            ["Email", "InApp", "Push"],
            BindingKeys(transport, "notification-campaigns", "campaigns-dispatch")
        );
        Assert.Equal(["Sms"], BindingKeys(transport, "sms-campaigns", "campaigns-dispatch"));
    }

    // Guardar antes de publicar: la unidad sale por el outbox durable, como antes por el fanout.
    [Fact]
    public void Dispatch_exchange_sends_through_the_durable_outbox()
    {
        var runtime = factory.Services.GetRequiredService<IWolverineRuntime>();
        var exchange = Transport().Exchanges["campaigns-dispatch"];
        exchange.Compile(runtime);

        Assert.Equal(Wolverine.Configuration.EndpointMode.Durable, exchange.Mode);
    }

    // Campaigns declara las colas de los carriles como las declaran sus dueños: una unidad publicada antes de que
    // arranque su consumidor espera en su cola en vez de perderse.
    [Theory]
    [InlineData("notification-campaigns")]
    [InlineData("sms-campaigns")]
    [InlineData("campaigns-results")]
    public void Lane_queues_are_declared_like_a_listener_queue(string queueName)
    {
        var transport = Transport();

        var target = Describe(transport.Queues[queueName]);
        var listener = Describe(transport.Queues["campaigns-events"]);
        output.WriteLine($"{queueName}: {target}");

        Assert.Equal(listener, target);
    }

    [Fact]
    public void Results_go_only_to_the_campaigns_results_exchange()
    {
        var envelope = Assert.Single(Route(Result()));

        Assert.Equal("rabbitmq://exchange/campaigns-results", envelope.Destination?.ToString());
    }

    [Fact]
    public void Campaigns_listens_to_its_results_queue()
    {
        var transport = Transport();
        var queue = transport.Queues["campaigns-results"];

        Assert.True(queue.IsListener);
        // Fanout: la clave no cuenta, basta el enlace.
        Assert.Single(BindingKeys(transport, "campaigns-results", "campaigns-results"));
        Assert.Equal(ExchangeType.Fanout, transport.Exchanges["campaigns-results"].ExchangeType);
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
