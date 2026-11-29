using System.Collections.Concurrent;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using JasperFx.CodeGeneration.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.RabbitMQ;
using Xunit.Abstractions;

namespace TaxVision.Notification.Tests.Integration;

/// <summary>Lo que vio cada lado del banco de carriles.</summary>
public sealed class CampaignLaneBrokerProbe
{
    public ConcurrentBag<(string Channel, string Queue)> Units { get; } = [];
    public ConcurrentBag<string> Results { get; } = [];
}

/// <summary>Ejecutor de prueba: anota por qué cola llegó la unidad y devuelve su resultado.</summary>
public static class CampaignLaneExecutorProbe
{
    public static CampaignDispatchResultIntegrationEvent Handle(
        CampaignDispatchRequestedIntegrationEvent evt,
        Envelope envelope,
        CampaignLaneBrokerProbe probe
    )
    {
        probe.Units.Add((evt.Channel, envelope.Destination?.Segments.Last() ?? string.Empty));
        return new CampaignDispatchResultIntegrationEvent
        {
            TenantId = evt.TenantId,
            CampaignId = evt.CampaignId,
            RunId = evt.RunId,
            DispatchId = evt.DispatchId,
            Outcome = "Delivered",
        };
    }
}

public static class CampaignLaneResultProbe
{
    public static void Handle(CampaignDispatchResultIntegrationEvent result, CampaignLaneBrokerProbe probe) =>
        probe.Results.Add(result.DispatchId);
}

/// <summary>
/// PB3 contra el RabbitMQ local: el exchange directo enruta cada unidad por su canal (Email, Push e InApp a la cola
/// de Notification, Sms a la de Sms), los dos lados declaran el exchange y las colas sin chocar, y cada unidad
/// enrutada vuelve con un resultado (unidades = resultados). Mismas construcciones de Wolverine que los Program.cs,
/// con nombres propios de la prueba y objetos que el broker borra solo al cerrar los hosts (auto-delete).
/// </summary>
public sealed class CampaignLaneBrokerIntegrationTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly string[] NotificationChannels = ["Email", "Push", "InApp"];

    private readonly string _prefix = $"pb3-it-{Guid.NewGuid():N}"[..15];
    private readonly CampaignLaneBrokerProbe _probe = new();
    private IHost _campaigns = null!;
    private IHost _executors = null!;

    private string DispatchExchange => $"{_prefix}-dispatch";
    private string ResultsExchange => $"{_prefix}-results";
    private string NotificationQueue => $"{_prefix}-notification";
    private string SmsQueue => $"{_prefix}-sms";
    private string ResultsQueue => $"{_prefix}-results";

    public async Task InitializeAsync()
    {
        var rabbitUri = RabbitUri();
        // Campaigns primero: declara las colas de los carriles antes de que exista su consumidor.
        _campaigns = await StartAsync(
            rabbitUri,
            typeof(CampaignLaneResultProbe),
            (options, rabbit) =>
            {
                options
                    .PublishMessagesToRabbitMqExchange<CampaignDispatchRequestedIntegrationEvent>(
                        DispatchExchange,
                        dispatch => dispatch.Channel
                    )
                    .ExchangeType(ExchangeType.Direct);
                DeclareDispatchLanes(rabbit);
                rabbit.DeclareExchange(ResultsExchange, exchange => exchange.AutoDelete = true);
                options.ListenToRabbitQueue(
                    ResultsQueue,
                    queue =>
                    {
                        queue.AutoDelete = true;
                        queue.BindExchange(ResultsExchange);
                    }
                );
            }
        );
        _executors = await StartAsync(
            rabbitUri,
            typeof(CampaignLaneExecutorProbe),
            (options, rabbit) =>
            {
                DeclareDispatchLanes(rabbit);
                rabbit.DeclareQueue(ResultsQueue, queue => queue.AutoDelete = true);
                options
                    .PublishMessage<CampaignDispatchResultIntegrationEvent>()
                    .ToRabbitExchange(
                        ResultsExchange,
                        exchange =>
                        {
                            exchange.AutoDelete = true;
                            exchange.BindQueue(ResultsQueue);
                        }
                    );
                options.ListenToRabbitQueue(NotificationQueue, queue => queue.AutoDelete = true);
                options.ListenToRabbitQueue(SmsQueue, queue => queue.AutoDelete = true);
            }
        );
    }

    public async Task DisposeAsync()
    {
        foreach (var host in new[] { _executors, _campaigns })
        {
            if (host is null)
                continue;
            await host.StopAsync();
            host.Dispose();
        }
    }

    [Fact]
    public async Task Each_unit_reaches_the_lane_of_its_channel_and_returns_one_result()
    {
        var bus = _campaigns.Services.GetRequiredService<IMessageBus>();
        var channels = new[] { "Email", "Push", "InApp", "Sms" };
        var sent = new List<string>();
        foreach (var channel in channels)
        {
            for (var i = 0; i < 10; i++)
            {
                var dispatchId = $"{channel}-{i}";
                sent.Add(dispatchId);
                await bus.PublishAsync(Dispatch(channel, dispatchId));
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (_probe.Results.Count < sent.Count && DateTime.UtcNow < deadline)
            await Task.Delay(100);

        output.WriteLine(
            $"Unidades: {sent.Count}; recibidas: {_probe.Units.Count}; resultados: {_probe.Results.Count}"
        );
        Assert.Equal(sent.Order(StringComparer.Ordinal), _probe.Results.Order(StringComparer.Ordinal));
        Assert.All(
            _probe.Units,
            unit => Assert.Equal(NotificationChannels.Contains(unit.Channel) ? NotificationQueue : SmsQueue, unit.Queue)
        );
        Assert.Equal(sent.Count, _probe.Units.Count);
    }

    // Los dos lados declaran el exchange directo y las colas de los carriles con los mismos parámetros.
    private void DeclareDispatchLanes(Wolverine.RabbitMQ.Internal.RabbitMqTransportExpression rabbit)
    {
        rabbit.DeclareExchange(
            DispatchExchange,
            exchange =>
            {
                exchange.ExchangeType = ExchangeType.Direct;
                exchange.AutoDelete = true;
            }
        );
        rabbit.DeclareQueue(NotificationQueue, queue => queue.AutoDelete = true);
        rabbit.DeclareQueue(SmsQueue, queue => queue.AutoDelete = true);
        foreach (var channel in NotificationChannels)
            rabbit.BindExchange(DispatchExchange, ExchangeType.Direct).ToQueue(NotificationQueue, channel);
        rabbit.BindExchange(DispatchExchange, ExchangeType.Direct).ToQueue(SmsQueue, "Sms");
    }

    private async Task<IHost> StartAsync(
        Uri rabbitUri,
        Type handler,
        Action<WolverineOptions, Wolverine.RabbitMQ.Internal.RabbitMqTransportExpression> configure
    ) =>
        await Host.CreateDefaultBuilder()
            .UseWolverine(options =>
            {
                options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;
                options.Discovery.DisableConventionalDiscovery();
                options.Discovery.IncludeType(handler);
                options.Services.AddSingleton(_probe);
                configure(options, options.UseRabbitMq(rabbitUri).AutoProvision());
            })
            .StartAsync();

    private static Uri RabbitUri() =>
        new(
            Environment.GetEnvironmentVariable("NOTIFICATION_RABBITMQ_URI")
                ?? new ConfigurationBuilder().AddUserSecrets("f7c2d8e1-3b5a-4c97-8d1e-notification1").Build()[
                    "RabbitMq:Uri"
                ]
                ?? throw new InvalidOperationException(
                    "Set NOTIFICATION_RABBITMQ_URI or RabbitMq:Uri in the Notification user-secrets."
                )
        );

    private static CampaignDispatchRequestedIntegrationEvent Dispatch(string channel, string dispatchId) =>
        new()
        {
            TenantId = Guid.NewGuid(),
            CampaignId = Guid.NewGuid(),
            RunId = Guid.NewGuid(),
            RecipientId = Guid.NewGuid(),
            AttemptNo = 1,
            DispatchId = dispatchId,
            Channel = channel,
            ContactRef = "c-1",
        };
}
