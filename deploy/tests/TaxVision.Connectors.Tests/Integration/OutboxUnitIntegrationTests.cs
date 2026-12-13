using System.Collections.Concurrent;
using BuildingBlocks.Messaging.ConnectorsIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Connectors.Application.Abstractions;

namespace TaxVision.Connectors.Tests.Integration;

/// <summary>Los buzones cuyo aviso de conexi�n lleg� a su destino.</summary>
public static class ConnectedMailboxProbeHandler
{
    public static ConcurrentBag<Guid> Received { get; } = [];

    public static void Handle(ConnectorsTenantEmailAccountConnectedIntegrationEvent message) =>
        Received.Add(message.AccountId);
}

/// <summary>Conectar un buzón usa dos unidades en la misma petición: el aviso de las dos tiene que salir.</summary>
[Collection(ConnectorsJobHost.Collection)]
public sealed class OutboxUnitIntegrationTests : IAsyncLifetime
{
    private readonly ConnectorsJobHost _host = new("conunit");

    public Task InitializeAsync() =>
        _host.StartAsync(
            _ => { },
            options => options.Discovery.IncludeType(typeof(ConnectedMailboxProbeHandler)),
            receiveNotices: true
        );

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task Every_unit_of_the_same_request_sends_its_notice()
    {
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await using var scope = _host.Services.CreateAsyncScope();
        var unit = scope.ServiceProvider.GetRequiredService<IOutboxUnit>();

        await PublishAsync(unit, first);
        await PublishAsync(unit, second);

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!ConnectedMailboxProbeHandler.Received.Contains(second) && DateTime.UtcNow < deadline)
            await Task.Delay(100);
        Assert.Contains(first, ConnectedMailboxProbeHandler.Received);
        Assert.Contains(second, ConnectedMailboxProbeHandler.Received);
    }

    private static Task PublishAsync(IOutboxUnit unit, Guid accountId) =>
        unit.RunAsync(
            async (bus, _) =>
            {
                await bus.PublishAsync(
                    new ConnectorsTenantEmailAccountConnectedIntegrationEvent
                    {
                        TenantId = Guid.NewGuid(),
                        AccountId = accountId,
                        ProviderCode = "Gmail",
                        EmailAddress = "office@conunit.test",
                        ConnectedAtUtc = DateTime.UtcNow,
                    }
                );
                return true;
            }
        );
}
