using System.Collections.Concurrent;
using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Consumers.Communication;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>Timbre con la app cerrada: a quién llega, qué lleva y qué pasa cuando un proveedor falla.</summary>
public sealed class CallRingerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid CalleeId = Guid.NewGuid();
    private readonly InMemoryPushDevices _devices = new();
    private readonly Senders _senders = new();
    private readonly MemoryLogs _logs = new();
    private bool _canReceive = true;

    [Fact]
    public async Task Android_and_iphone_ring_with_ids_only()
    {
        Device(PushPlatform.Fcm, "android", ringsCalls: true);
        Device(PushPlatform.ApnsVoip, "a1b2");
        var call = Call();

        await Ringer().RingAsync(call, default);

        var android = Assert.Single(_senders.Fcm);
        Assert.True(android.DataOnly);
        Assert.Equal("android", android.Token);
        Assert.InRange(android.TimeToLive!.Value.TotalSeconds, 50, 60);
        var iphone = Assert.Single(_senders.Voip);
        Assert.Equal("a1b2", iphone.Token);
        Assert.Equal(call.RingExpiresAtUtc, iphone.ExpiresAtUtc);
        Assert.Equal(
            [
                "callId",
                "conversationId",
                "kind",
                "recipientUserId",
                "ringExpiresAtUtc",
                "ringingAtUtc",
                "tenantId",
                "type",
            ],
            android.Data!.Keys.Order(StringComparer.Ordinal)
        );
        Assert.Equal("call.incoming", iphone.Data["type"]);
    }

    [Fact]
    public async Task The_same_event_rings_each_device_once()
    {
        Device(PushPlatform.Fcm, "android", ringsCalls: true);
        Device(PushPlatform.ApnsVoip, "a1b2");
        var call = Call();

        await Ringer().RingAsync(call, default);
        await Ringer().RingAsync(call, default);

        Assert.Single(_senders.Fcm);
        Assert.Single(_senders.Voip);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_provider_down_does_not_stop_the_other_and_only_it_is_retried(bool appleDown)
    {
        Device(PushPlatform.Fcm, "android", ringsCalls: true);
        Device(PushPlatform.ApnsVoip, "a1b2");
        _senders.Fail = token => token == (appleDown ? "a1b2" : "android") ? PushErrorCodes.Unavailable : null;
        var call = Call();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Ringer().RingAsync(call, default));
        _senders.Fail = _ => null;
        await Ringer().RingAsync(call, default);

        Assert.Equal(appleDown ? 1 : 2, _senders.Fcm.Count);
        Assert.Equal(appleDown ? 2 : 1, _senders.Voip.Count);
    }

    [Fact]
    public async Task An_exception_from_a_provider_is_retried()
    {
        Device(PushPlatform.ApnsVoip, "a1b2");
        _senders.Fail = _ => throw new HttpRequestException("down");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Ringer().RingAsync(Call(), default));

        Assert.Equal(PushErrorCodes.Unavailable, error.Message);
    }

    [Fact]
    public async Task A_dead_token_is_revoked_and_a_missing_key_is_not_retried()
    {
        var dead = Device(PushPlatform.ApnsVoip, "a1b2");
        var unconfigured = Device(PushPlatform.ApnsVoip, "c3d4");
        _senders.Fail = token => token == "a1b2" ? PushErrorCodes.TokenInvalid : PushErrorCodes.NotConfigured;

        await Ringer().RingAsync(Call(), default);

        Assert.False(dead.IsActive);
        Assert.True(unconfigured.IsActive);
    }

    [Fact]
    public async Task An_expired_call_or_a_user_without_calls_does_not_ring()
    {
        Device(PushPlatform.Fcm, "android", ringsCalls: true);

        await Ringer().RingAsync(Call() with { RingExpiresAtUtc = DateTime.UtcNow.AddSeconds(-2) }, default);
        _canReceive = false;
        await Ringer().RingAsync(Call(), default);

        Assert.Empty(_senders.Fcm);
    }

    // iOS cierra la app si un push VoIP no muestra una llamada.
    [Fact]
    public async Task Stopping_only_goes_to_android()
    {
        Device(PushPlatform.Fcm, "android", ringsCalls: true);
        Device(PushPlatform.ApnsVoip, "a1b2");
        var callId = Guid.NewGuid();

        await Ringer().StopAsync(new(TenantId, callId, CalleeId, CallStopReasons.Cancelled, DateTime.UtcNow), default);

        Assert.Empty(_senders.Voip);
        var sent = Assert.Single(_senders.Fcm);
        Assert.True(sent.DataOnly);
        Assert.Equal("call.stopped", sent.Data!["type"]);
        Assert.Equal("cancelled", sent.Data["reason"]);
        Assert.Equal(callId.ToString(), sent.Data["callId"]);
    }

    [Fact]
    public async Task An_old_stop_is_dropped()
    {
        Device(PushPlatform.Fcm, "android", ringsCalls: true);

        await Ringer()
            .StopAsync(
                new(TenantId, Guid.NewGuid(), CalleeId, CallStopReasons.Missed, DateTime.UtcNow.AddMinutes(-2)),
                default
            );

        Assert.Empty(_senders.Fcm);
    }

    // Una app que ya muestra el timbre no recibe además el aviso normal; las demás, igual que siempre.
    [Fact]
    public async Task The_normal_notice_skips_devices_that_ring()
    {
        Device(PushPlatform.Fcm, "new-app", ringsCalls: true);
        Device(PushPlatform.Fcm, "old-app");
        Device(PushPlatform.Web, "browser");
        var harness = new NotificationDispatcherHarness(_senders, _devices);

        await CallNoticeLane.RunAsync(Call(), harness.Dispatcher);

        Assert.Equal(["browser", "old-app"], _senders.Fcm.Select(m => m.Token).Order(StringComparer.Ordinal));
        Assert.All(_senders.Fcm, m => Assert.False(m.DataOnly));
    }

    private CallRinger Ringer() =>
        new(
            new RingingDevices(_devices),
            _devices,
            _senders,
            _senders,
            _logs,
            new InlinePushAttemptRecorder(_logs),
            TestDeliveryGates.Open(),
            new Recipients(() => _canReceive),
            new NoOpNotificationDispatchMetrics(),
            new NoOpUnitOfWork(),
            TimeProvider.System,
            NullLogger<CallRinger>.Instance
        );

    private PushDeviceToken Device(PushPlatform platform, string token, bool ringsCalls = false)
    {
        var device = PushDeviceToken
            .Register(TenantId, CalleeId, platform, token, deviceId: null, ringsCalls: ringsCalls)
            .Value;
        _devices.All.Add(device);
        return device;
    }

    private static CallStartedIntegrationEvent Call() =>
        new()
        {
            TenantId = TenantId,
            CallId = Guid.NewGuid(),
            CallerUserId = Guid.NewGuid(),
            CalleeUserId = CalleeId,
            Kind = "Audio",
            RingingAtUtc = DateTime.UtcNow,
            RingExpiresAtUtc = DateTime.UtcNow.AddSeconds(60),
        };

    private sealed class RingingDevices(InMemoryPushDevices devices) : ICallDeviceReader
    {
        public Task<IReadOnlyList<PushDeviceToken>> ListRingingAsync(
            Guid tenantId,
            Guid userId,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<PushDeviceToken>>(
                devices.All.Where(d => d.IsActive && (d.Platform == PushPlatform.ApnsVoip || d.RingsCalls)).ToList()
            );
    }

    private sealed class Senders : IPushSender, IVoipPushSender
    {
        public ConcurrentQueue<PushMessage> Fcm { get; } = [];
        public ConcurrentQueue<VoipPushMessage> Voip { get; } = [];
        public Func<string, string?> Fail { get; set; } = _ => null;

        public Task<Result> SendAsync(PushMessage message, CancellationToken ct = default)
        {
            Fcm.Enqueue(message);
            return ResultFor(message.Token);
        }

        public Task<Result> SendAsync(VoipPushMessage message, CancellationToken ct = default)
        {
            Voip.Enqueue(message);
            return ResultFor(message.Token);
        }

        private Task<Result> ResultFor(string token) =>
            Task.FromResult(Fail(token) is { } code ? Result.Failure(new Error(code, "scripted")) : Result.Success());
    }

    private sealed class MemoryLogs : INotificationLogRepository
    {
        private readonly ConcurrentQueue<NotificationLog> _rows = [];

        public Task AddAsync(NotificationLog log, CancellationToken ct = default)
        {
            _rows.Enqueue(log);
            return Task.CompletedTask;
        }

        public Task<NotificationLog?> GetByRelatedEventAsync(
            Guid tenantId,
            Guid relatedEventId,
            string kind,
            NotificationChannel channel,
            string recipient,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                _rows.LastOrDefault(l =>
                    l.TenantId == tenantId
                    && l.RelatedEventId == relatedEventId
                    && l.Kind == kind
                    && l.Channel == channel
                    && l.Recipient == recipient
                )
            );

        public Task<(IReadOnlyList<NotificationLog> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            NotificationStatus? status,
            int page,
            int size,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<NotificationLog?> GetByRelatedEventIdAsync(
            Guid tenantId,
            Guid relatedEventId,
            string templateKey,
            string recipient,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class Recipients(Func<bool> canReceive) : IRecipientResolver
    {
        public Task<IReadOnlyList<Guid>> ResolveAsync(ByPermission audience, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Result<IReadOnlyList<Guid>>> ResolveAsync(
            NotificationAudience audience,
            RecipientValidation validation,
            CancellationToken ct = default
        ) => Task.FromResult(Result.Success<IReadOnlyList<Guid>>(canReceive() ? [CalleeId] : []));
    }

    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }
}
