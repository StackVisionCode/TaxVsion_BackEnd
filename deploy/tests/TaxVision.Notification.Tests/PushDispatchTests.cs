using BuildingBlocks.Results;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// CMP-030 y acceso por plataforma: en campañas solo cuentan los dispositivos con actividad en los últimos 30 días
/// y de una aplicación con acceso (<c>access.client_portal</c> para Web, <c>access.client_mobile</c> para la app).
/// </summary>
public sealed class PushDispatchTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private readonly RecordingSender _sender = new();
    private readonly InMemoryPushDevices _devices = new();

    private void Register(string token, PushPlatform platform, int idleDays, Guid? sessionId = null) =>
        _devices.All.Add(
            PushDeviceToken
                .Register(Tenant, User, platform, token, null, sessionId, DateTime.UtcNow.AddDays(-idleDays))
                .Value
        );

    private Task<PushDispatchOutcome> DispatchAsync(PushDispatchRequest request, ITenantAppAccess? access = null) =>
        new NotificationDispatcherHarness(
            pushSender: _sender,
            pushDeviceTokens: _devices,
            appAccess: access
        ).Dispatcher.DispatchPushAsync(request);

    private static PushDispatchRequest Campaign() =>
        Transactional() with
        {
            DeviceMaxIdle = TimeSpan.FromDays(30),
            RequireAppAccess = true,
            Priority = PushPriority.Normal,
        };

    private static PushDispatchRequest Transactional() =>
        new(
            Tenant,
            User,
            "Office news",
            "Body",
            NotificationCategory.OfficeUpdates,
            "campaign.office_update",
            "campaign.office_update",
            RelatedEventId: null,
            CorrelationId: "corr"
        );

    [Fact]
    public async Task A_token_idle_for_45_days_is_not_used_in_campaigns()
    {
        Register("stale", PushPlatform.Fcm, idleDays: 45);
        Register("fresh", PushPlatform.Fcm, idleDays: 2);

        var outcome = await DispatchAsync(Campaign());

        Assert.Null(outcome.Error);
        Assert.Equal("fresh", Assert.Single(_sender.Sent).Token);
        Assert.Equal(1, outcome.DevicesAttempted);
    }

    [Fact]
    public async Task Only_stale_tokens_means_no_device_for_the_campaign()
    {
        Register("stale", PushPlatform.Web, idleDays: 45, sessionId: Guid.NewGuid());
        Register("stale-no-session", PushPlatform.Fcm, idleDays: 31);

        var outcome = await DispatchAsync(Campaign());

        Assert.Equal("Notification.NoPushDevices", outcome.Error!.Code);
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task A_stale_token_still_receives_transactional_pushes()
    {
        Register("stale", PushPlatform.Fcm, idleDays: 45);

        var outcome = await DispatchAsync(Transactional());

        Assert.Null(outcome.Error);
        Assert.Single(_sender.Sent);
    }

    [Fact]
    public async Task Fcm_without_client_mobile_access_is_not_used_and_web_still_is()
    {
        Register("android", PushPlatform.Fcm, idleDays: 1);
        Register("browser", PushPlatform.Web, idleDays: 1);

        var outcome = await DispatchAsync(Campaign(), new AccessOnly(PushPlatformAccess.ClientPortal));

        Assert.Null(outcome.Error);
        Assert.Equal("browser", Assert.Single(_sender.Sent).Token);
    }

    [Fact]
    public async Task Without_any_app_access_the_campaign_has_no_device()
    {
        Register("android", PushPlatform.Fcm, idleDays: 1);
        Register("browser", PushPlatform.Web, idleDays: 1);

        var outcome = await DispatchAsync(Campaign(), new AccessOnly());

        Assert.Equal("Notification.NoPushDevices", outcome.Error!.Code);
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task The_inherited_platform_value_lets_every_platform_through()
    {
        Register("android", PushPlatform.Fcm, idleDays: 1);
        Register("browser", PushPlatform.Web, idleDays: 1);

        await DispatchAsync(Campaign());

        Assert.Equal(2, _sender.Sent.Count);
    }

    [Fact]
    public void Each_platform_maps_to_its_access_key()
    {
        Assert.Equal("access.client_portal", PushPlatformAccess.KeyFor(PushPlatform.Web));
        Assert.Equal("access.client_mobile", PushPlatformAccess.KeyFor(PushPlatform.Fcm));
        Assert.Equal("access.client_mobile", PushPlatformAccess.KeyFor(PushPlatform.Apns));
    }

    /// <summary>Doble de la proyección de acceso (Inv. 05): solo las claves que se le pasan.</summary>
    private sealed class AccessOnly(params string[] keys) : ITenantAppAccess
    {
        public Task<bool> HasAccessAsync(Guid tenantId, string accessKey, CancellationToken ct) =>
            Task.FromResult(keys.Contains(accessKey));
    }

    private sealed class RecordingSender : IPushSender
    {
        public List<PushMessage> Sent { get; } = [];

        public Task<Result> SendAsync(PushMessage message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.FromResult(Result.Success());
        }
    }
}
