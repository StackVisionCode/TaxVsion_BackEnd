using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Web.Hosting;
using BuildingBlocks.Web.Ops;
using JasperFx;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.ErrorHandling;
using Wolverine.SqlServer;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Integration;

/// <summary>
/// V2-F8-L01 contra SQL Server real: un mensaje que falla llega a la cola de errores y el lector lo cuenta por tipo
/// y id (sin cuerpo); descartarlo lo quita y reintentarlo lo vuelve a entregar al handler. Ambos publican la
/// auditoría del operador. Esquema propio por prueba, borrado al terminar.
/// </summary>
public sealed class PlatformOpsMessagingIntegrationTests : IAsyncLifetime
{
    private readonly string _schema = BuildingBlocksTestDatabase.NewSchema("bbops");

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => BuildingBlocksTestDatabase.DropSchemaAsync(_schema);

    [Fact(Timeout = 180_000)]
    public async Task Counts_dead_letters_and_discards_one()
    {
        var probe = new OpsProbe();
        using var host = await StartHostAsync(probe);
        var bus = host.Services.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new OpsFailingPing(Guid.NewGuid()));

        var status = await WaitForDeadLettersAsync(host, 1);

        Assert.Equal("bbops", status.Service);
        var entry = Assert.Single(status.RecentDeadLetters);
        Assert.EndsWith(nameof(OpsFailingPing), entry.MessageType, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(typeof(InvalidOperationException).FullName, entry.ExceptionType);
        Assert.NotNull(status.DeadLetters.OldestAgeSeconds);
        Assert.Equal(1, Assert.Single(status.DeadLetterTypes).Count);

        var discarded = await ActAsync(host, entry.Id, replay: false);
        Assert.True(discarded.IsSuccess);
        Assert.Equal(0, (await ReadAsync(host)).DeadLetters.Count);
        var audit = await probe.Audit.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PlatformOpsAuditActions.DeadLetterDiscard, audit.Action);
        Assert.Equal(entry.Id.ToString(), audit.ResourceId);
        Assert.Equal("Discarding a poison message", audit.Reason);
    }

    [Fact(Timeout = 180_000)]
    public async Task Replay_delivers_the_same_message_again()
    {
        var probe = new OpsProbe();
        using var host = await StartHostAsync(probe);
        var id = Guid.NewGuid();
        await host.Services.GetRequiredService<IMessageBus>().PublishAsync(new OpsFailingPing(id));
        var entry = Assert.Single((await WaitForDeadLettersAsync(host, 1)).RecentDeadLetters);

        probe.ShouldFail = false;
        Assert.True((await ActAsync(host, entry.Id, replay: true)).IsSuccess);

        Assert.Equal(id, await probe.Handled.Task.WaitAsync(TimeSpan.FromSeconds(60)));
        Assert.Equal(
            PlatformOpsAuditActions.DeadLetterReplay,
            (await probe.Audit.Task.WaitAsync(TimeSpan.FromSeconds(30))).Action
        );
    }

    // Las bases de la flota tienen la columna timestamp (default getutcdate()); un esquema nuevo no.
    [Fact(Timeout = 180_000)]
    public async Task Outbox_age_comes_from_timestamp_when_the_column_exists()
    {
        using var host = await StartHostAsync(new OpsProbe());
        Assert.Null((await ReadAsync(host)).Outbox.OldestAgeSeconds);

        await BuildingBlocksTestDatabase.ExecuteAsync(
            $"ALTER TABLE [{_schema}].[wolverine_outgoing_envelopes] ADD [timestamp] datetimeoffset NULL DEFAULT getutcdate();"
        );
        await BuildingBlocksTestDatabase.ExecuteAsync(
            $"INSERT INTO [{_schema}].[wolverine_outgoing_envelopes] (id, owner_id, destination, body, attempts, message_type, [timestamp]) "
                + $"VALUES ('{Guid.NewGuid()}', 999999, 'rabbitmq://exchange/bbops-nowhere', 0x00, 0, 'ops.ping', DATEADD(MINUTE, -20, SYSDATETIMEOFFSET()));"
        );

        var outbox = (await ReadAsync(host)).Outbox;
        Assert.Equal(1, outbox.Count);
        Assert.InRange(outbox.OldestAgeSeconds!.Value, 1190, 1300);
    }

    [Fact(Timeout = 180_000)]
    public async Task An_unknown_id_or_a_short_reason_is_rejected()
    {
        using var host = await StartHostAsync(new OpsProbe());

        var unknown = await ActAsync(host, Guid.NewGuid(), replay: true);
        var shortReason = await ActAsync(host, Guid.NewGuid(), replay: true, reason: "short");

        Assert.Equal(PlatformOpsErrors.DeadLetterNotFound, unknown.Error);
        Assert.Equal("Platform.ReasonInvalid", shortReason.Error.Code);
    }

    private static async Task<MessagingStatusResponse> WaitForDeadLettersAsync(IHost host, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var status = await ReadAsync(host);
            if (status.DeadLetters.Count >= count || DateTime.UtcNow > deadline)
                return status;
            await Task.Delay(250);
        }
    }

    private static async Task<MessagingStatusResponse> ReadAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessagingStatusReader>().ReadAsync();
    }

    private static async Task<global::BuildingBlocks.Results.Result<DeadLetterActionResponse>> ActAsync(
        IHost host,
        Guid id,
        bool replay,
        string reason = "Discarding a poison message"
    )
    {
        await using var scope = host.Services.CreateAsyncScope();
        var op = scope.ServiceProvider.GetRequiredService<IDeadLetterOperator>();
        var request = new DeadLetterActionRequest(reason, Guid.NewGuid(), "203.0.113.7", "corr-ops-test");
        return replay ? await op.ReplayAsync(id, request) : await op.DiscardAsync(id, request);
    }

    private async Task<IHost> StartHostAsync(OpsProbe probe) =>
        await Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(c =>
                c.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["PlatformAudit:Enabled"] = "true",
                        ["ConnectionStrings:Redis"] = LocalBrokers.RedisConnectionString,
                    }
                )
            )
            .ConfigureServices((context, services) => services.AddPlatformOps(context.Configuration, "bbops"))
            .UseWolverine(options =>
            {
                options.ServiceName = "bb-platform-ops-test";
                options
                    .Discovery.DisableConventionalDiscovery()
                    .IncludeType(typeof(OpsFailingPingHandler))
                    .IncludeType(typeof(OpsAuditCaptureHandler));
                options.Services.AddSingleton(probe);
                options.PersistMessagesWithSqlServer(BuildingBlocksTestDatabase.ConnectionString, _schema);
                options.AutoBuildMessageStorageOnStartup = AutoCreate.CreateOrUpdate;
                options.Durability.Mode = DurabilityMode.Solo;
                options.Durability.ScheduledJobFirstExecution = TimeSpan.FromMilliseconds(100);
                options.Durability.ScheduledJobPollingTime = TimeSpan.FromSeconds(1);
                options.OnException<InvalidOperationException>().MoveToErrorQueue();
                options.UseTaxVisionDurableLocalQueues();
            })
            .StartAsync();
}

public sealed record OpsFailingPing(Guid Id);

public sealed class OpsProbe
{
    public volatile bool ShouldFail = true;

    public TaskCompletionSource<Guid> Handled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource<PlatformOperatorActionRecordedIntegrationEvent> Audit { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public static class OpsFailingPingHandler
{
    public static void Handle(OpsFailingPing message, OpsProbe probe)
    {
        if (probe.ShouldFail)
            throw new InvalidOperationException("Always fails while the probe says so.");
        probe.Handled.TrySetResult(message.Id);
    }
}

public static class OpsAuditCaptureHandler
{
    public static void Handle(PlatformOperatorActionRecordedIntegrationEvent message, OpsProbe probe) =>
        probe.Audit.TrySetResult(message);
}
