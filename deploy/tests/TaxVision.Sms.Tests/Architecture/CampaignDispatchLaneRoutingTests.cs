using System.Runtime.CompilerServices;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;
using Wolverine.RabbitMQ;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Runtime;
using Xunit.Abstractions;

namespace TaxVision.Sms.Tests.Architecture;

/// <summary>
/// Las unidades SMS de campaña entran por <c>sms-campaigns</c> (solo el canal Sms) y el resultado vuelve a
/// Campaigns por <c>campaigns-results</c>, fuera del fanout <c>taxvision-events</c>. Se mide sobre el runtime real.
/// </summary>
public sealed class CampaignDispatchLaneRoutingTests(SmsRoutingHostFactory factory, ITestOutputHelper output)
    : IClassFixture<SmsRoutingHostFactory>
{
    [Fact]
    public void Sms_listens_to_its_campaign_queue_for_the_sms_channel_only()
    {
        var transport = Transport();

        Assert.True(transport.Queues["sms-campaigns"].IsListener);
        Assert.Equal(ExchangeType.Direct, transport.Exchanges["campaigns-dispatch"].ExchangeType);
        Assert.Equal(["Sms"], BindingKeys(transport, "sms-campaigns", "campaigns-dispatch"));
        Assert.Empty(BindingKeys(transport, "sms-events", "campaigns-dispatch"));
    }

    [Theory]
    [InlineData("sms-campaigns")]
    [InlineData("campaigns-results")]
    public void Campaign_queues_are_declared_like_the_events_queue(string queueName)
    {
        var transport = Transport();
        var target = Describe(transport.Queues[queueName]);
        output.WriteLine($"{queueName}: {target}");

        Assert.Equal(Describe(transport.Queues["sms-events"]), target);
    }

    [Fact]
    public void Results_go_only_to_the_campaigns_results_exchange()
    {
        var message = RuntimeHelpers.GetUninitializedObject(typeof(CampaignDispatchResultIntegrationEvent));
        var envelope = Assert.Single(
            factory
                .Services.GetRequiredService<IWolverineRuntime>()
                .RoutingFor(message.GetType())
                .RouteForPublish(message, null)
        );

        Assert.Equal("rabbitmq://exchange/campaigns-results", envelope.Destination?.ToString());
        Assert.Single(BindingKeys(Transport(), "campaigns-results", "campaigns-results"));
    }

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
