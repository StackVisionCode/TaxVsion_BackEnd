using System.Collections.Concurrent;
using JasperFx;
using JasperFx.CodeGeneration.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.SqlServer;
using Xunit.Abstractions;

namespace TaxVision.Notification.Tests.Integration;

public sealed record LaneCampaignUnitShared(int Index);

public sealed record LaneCampaignUnitApart(int Index);

public sealed record LaneChatPush(string Scenario, DateTimeOffset PublishedAt);

/// <summary>Cuándo empezó el Push de chat de cada escenario.</summary>
public sealed class LaneProbe
{
    public const int FcmMilliseconds = 40;

    public ConcurrentDictionary<string, TimeSpan> Waits { get; } = new();
}

public static class LaneCampaignUnitConsumer
{
    public static Task Handle(LaneCampaignUnitShared message, CancellationToken ct) =>
        Task.Delay(LaneProbe.FcmMilliseconds, ct);

    public static Task Handle(LaneCampaignUnitApart message, CancellationToken ct) =>
        Task.Delay(LaneProbe.FcmMilliseconds, ct);
}

public static class LaneChatPushConsumer
{
    public static void Handle(LaneChatPush message, LaneProbe probe) =>
        probe.Waits[message.Scenario] = DateTimeOffset.UtcNow - message.PublishedAt;
}

/// <summary>
/// PB3 (medición): espera de un Push de chat con 100 unidades de campaña en curso. Antes, las dos cosas compartían
/// el carril masivo (2 en paralelo); ahora la campaña tiene su carril (4) y el chat conserva el suyo (2). Banco
/// sintético sobre Wolverine y el almacén durable de SQL Server local, con la misma topología que Notification.
/// </summary>
public sealed class CampaignLaneLatencyIntegrationTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const int Units = 100;
    private const string Shared = "lane-shared";
    private const string Chat = "lane-chat";
    private const string Campaigns = "lane-campaigns";

    private readonly NotificationTempDatabase _database = new("notlane_");
    private readonly LaneProbe _probe = new();
    private IHost _host = null!;

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        _host = await Host.CreateDefaultBuilder()
            .UseWolverine(options =>
            {
                options.ServiceLocationPolicy = ServiceLocationPolicy.AllowedButWarn;
                options.Discovery.DisableConventionalDiscovery();
                options.Discovery.IncludeType(typeof(LaneCampaignUnitConsumer));
                options.Discovery.IncludeType(typeof(LaneChatPushConsumer));
                options.Durability.Mode = DurabilityMode.Solo;
                options.PersistMessagesWithSqlServer(_database.ConnectionString);
                options.AutoBuildMessageStorageOnStartup = AutoCreate.CreateOrUpdate;
                options.Policies.UseDurableLocalQueues();

                // Antes: campaña y chat en el mismo carril masivo.
                options.PublishMessage<LaneCampaignUnitShared>().ToLocalQueue(Shared);
                options.LocalQueue(Shared).MaximumParallelMessages(2).UseDurableInbox();

                // Ahora: cada uno en su carril.
                options.PublishMessage<LaneCampaignUnitApart>().ToLocalQueue(Campaigns);
                options.LocalQueue(Campaigns).MaximumParallelMessages(4).UseDurableInbox();
                options.LocalQueue(Chat).MaximumParallelMessages(2).UseDurableInbox();

                options.Services.AddSingleton(_probe);
            })
            .StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Chat_push_does_not_wait_behind_campaign_units()
    {
        var bus = _host.Services.GetRequiredService<IMessageBus>();

        // Calienta los handlers: el primer mensaje de cada tipo compila su código.
        await bus.PublishAsync(new LaneCampaignUnitShared(-1));
        await bus.PublishAsync(new LaneCampaignUnitApart(-1));
        await ChatWaitAsync(bus, "warmup-shared", Shared, burst: null);
        await ChatWaitAsync(bus, "warmup-apart", Chat, burst: null);

        var shared = await ChatWaitAsync(bus, "shared", Shared, i => new LaneCampaignUnitShared(i));
        var apart = await ChatWaitAsync(bus, "apart", Chat, i => new LaneCampaignUnitApart(i));

        output.WriteLine($"Chat detrás de {Units} unidades en el carril compartido: {shared.TotalMilliseconds:F0} ms");
        output.WriteLine($"Chat con la campaña en su carril: {apart.TotalMilliseconds:F0} ms");
        Assert.True(apart < shared / 3, $"apart={apart}, shared={shared}");
    }

    private async Task<TimeSpan> ChatWaitAsync(
        IMessageBus bus,
        string scenario,
        string chatQueue,
        Func<int, object>? burst
    )
    {
        if (burst is not null)
        {
            for (var i = 0; i < Units; i++)
                await bus.PublishAsync(burst(i));
        }
        await bus.EndpointFor(new Uri($"local://{chatQueue}"))
            .SendAsync(new LaneChatPush(scenario, DateTimeOffset.UtcNow));

        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (!_probe.Waits.ContainsKey(scenario) && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        // Deja vaciar los carriles antes del siguiente escenario.
        await Task.Delay(TimeSpan.FromSeconds(burst is null ? 0 : 3));
        return _probe.Waits.TryGetValue(scenario, out var wait)
            ? wait
            : throw new TimeoutException($"Chat push of '{scenario}' was not handled.");
    }
}
