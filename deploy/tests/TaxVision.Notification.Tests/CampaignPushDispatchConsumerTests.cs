using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Email.Sending.Campaign;
using TaxVision.Notification.Application.Push.Consumers;
using TaxVision.Notification.Domain.Emailing.Campaigns;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;
using TaxVision.Notification.Domain.Recipients;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// Ejecutor Push de campañas: resuelve el usuario de portal del cliente, respeta la preferencia por propósito e
/// informa con la verdad (Skipped con motivo cuando no envía), una sola vez por DispatchId.
/// </summary>
public sealed class CampaignPushDispatchConsumerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid PortalUser = Guid.NewGuid();

    private readonly RecordingPushSender _sender = new();
    private readonly InMemoryPushDevices _devices = new();
    private readonly RulePreferences _preferences = new();
    private readonly InMemoryUserEmailDirectoryRepository _directory = new();
    private readonly TestPortalAccounts _portalAccounts = new();
    private readonly InMemorySends _sends = new();

    private void LinkPortalAccount(Guid tenantId) =>
        _portalAccounts.Rows.Add(CustomerPortalAccountProjection.Create(tenantId, Customer, PortalUser));

    private void RegisterDevice(Guid userId, string token = "tok-1") =>
        _devices.All.Add(PushDeviceToken.Register(Tenant, userId, PushPlatform.Fcm, token, null).Value);

    private static CampaignDispatchRequestedIntegrationEvent Dispatch(
        string purpose = "OfficeUpdate",
        string? recipientKind = "Customer",
        string? contactRef = null,
        string dispatchId = "d-1",
        string body = "Hi {{first_name}}"
    ) =>
        new()
        {
            TenantId = Tenant,
            CorrelationId = "corr",
            CampaignId = Guid.NewGuid(),
            RunId = Guid.NewGuid(),
            RecipientId = Guid.NewGuid(),
            AttemptNo = 1,
            DispatchId = dispatchId,
            Channel = "Push",
            ContactRef = contactRef ?? Customer.ToString("N"),
            Email = "client@example.com",
            PhoneE164 = "+18095550101",
            RecipientName = "Ana Diaz",
            Subject = "Office news",
            Body = body,
            RecipientKind = recipientKind,
            Purpose = purpose,
            CollapseKey = "campaign-run-1",
        };

    private Task<CampaignDispatchResultIntegrationEvent?> HandleAsync(CampaignDispatchRequestedIntegrationEvent evt)
    {
        var dispatcher = new NotificationDispatcherHarness(
            pushSender: _sender,
            pushDeviceTokens: _devices,
            preferences: _preferences,
            userDirectory: _directory
        ).Dispatcher;
        return CampaignPushDispatchConsumer.Handle(
            new DispatchCampaignMessage(evt.TenantId, evt),
            dispatcher,
            TestPlatform.Settings,
            _portalAccounts,
            _sends,
            new NoSaveUnitOfWork(),
            Options.Create(new CampaignDispatchOptions()),
            new FixedCorrelationContext(),
            CancellationToken.None
        );
    }

    [Fact]
    public async Task A_client_without_portal_account_is_skipped()
    {
        var result = await HandleAsync(Dispatch());

        Assert.Equal(("Skipped", "no_portal_account"), (result!.Outcome, result.Reason));
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task A_portal_account_of_another_office_is_not_used()
    {
        LinkPortalAccount(Guid.NewGuid());
        RegisterDevice(PortalUser);

        var result = await HandleAsync(Dispatch());

        Assert.Equal("no_portal_account", result!.Reason);
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task An_office_update_reaches_the_portal_user_with_campaign_priority()
    {
        LinkPortalAccount(Tenant);
        RegisterDevice(PortalUser);

        var result = await HandleAsync(Dispatch());

        Assert.Equal("Accepted", result!.Outcome);
        Assert.Equal((1, 1), (result.DevicesAttempted, result.DevicesAccepted));
        var sent = Assert.Single(_sender.Sent);
        Assert.Equal(PushPriority.Normal, sent.Priority);
        Assert.Equal(TimeSpan.FromHours(24), sent.TimeToLive);
        Assert.Equal("campaign-run-1", sent.Tag);
        Assert.Equal("campaign.office_update", sent.Data!["kind"]);
        Assert.Equal(PortalUser.ToString(), sent.Data["recipientUserId"]);
        Assert.Equal("Hi Ana", sent.Body);
    }

    [Fact]
    public async Task A_promotion_without_opt_in_is_skipped_instead_of_accepted()
    {
        LinkPortalAccount(Tenant);
        RegisterDevice(PortalUser);

        var result = await HandleAsync(Dispatch(purpose: "Promotion"));

        Assert.Equal(("Skipped", "promotions_push_off"), (result!.Outcome, result.Reason));
        Assert.Empty(_sender.Sent);
    }

    // CMP-030: un dispositivo sin actividad hace 45 días no recibe campañas.
    [Fact]
    public async Task A_device_idle_for_45_days_is_not_used_and_the_unit_is_skipped_without_device()
    {
        LinkPortalAccount(Tenant);
        _devices.All.Add(
            PushDeviceToken
                .Register(Tenant, PortalUser, PushPlatform.Fcm, "old", null, nowUtc: DateTime.UtcNow.AddDays(-45))
                .Value
        );

        var result = await HandleAsync(Dispatch());

        Assert.Equal(("Skipped", "no_device"), (result!.Outcome, result.Reason));
        Assert.Empty(_sender.Sent);
    }

    // La ventana la fija la política de Campaigns y viaja en el contrato del dispatch.
    [Fact]
    public async Task The_freshness_window_of_the_dispatch_overrides_the_default()
    {
        LinkPortalAccount(Tenant);
        _devices.All.Add(
            PushDeviceToken
                .Register(Tenant, PortalUser, PushPlatform.Fcm, "old", null, nowUtc: DateTime.UtcNow.AddDays(-45))
                .Value
        );

        var result = await HandleAsync(Dispatch() with { DeviceMaxIdleDays = 60 });

        Assert.Equal("Accepted", result!.Outcome);
        Assert.Single(_sender.Sent);
    }

    [Fact]
    public async Task A_promotion_reaches_a_client_who_opted_in()
    {
        LinkPortalAccount(Tenant);
        RegisterDevice(PortalUser);
        _preferences.Turn(PortalUser, NotificationCategory.Promotions, enabled: true);

        var result = await HandleAsync(Dispatch(purpose: "Promotion"));

        Assert.Equal("Accepted", result!.Outcome);
        Assert.Equal("campaign.promotion", Assert.Single(_sender.Sent).Data!["kind"]);
    }

    [Fact]
    public async Task Office_updates_turned_off_are_skipped_with_their_reason()
    {
        LinkPortalAccount(Tenant);
        RegisterDevice(PortalUser);
        _preferences.Turn(PortalUser, NotificationCategory.OfficeUpdates, enabled: false);

        var result = await HandleAsync(Dispatch());

        Assert.Equal(("Skipped", "office_updates_push_off"), (result!.Outcome, result.Reason));
    }

    [Fact]
    public async Task A_client_without_devices_is_skipped_no_device()
    {
        LinkPortalAccount(Tenant);

        var result = await HandleAsync(Dispatch());

        Assert.Equal(("Skipped", "no_device"), (result!.Outcome, result.Reason));
    }

    [Fact]
    public async Task An_inactive_portal_user_is_skipped()
    {
        LinkPortalAccount(Tenant);
        RegisterDevice(PortalUser);
        _directory.Seed(Tenant, PortalUser, "client@example.com", isActive: false);

        var result = await HandleAsync(Dispatch());

        Assert.Equal(("Skipped", "user_inactive"), (result!.Outcome, result.Reason));
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task The_same_dispatch_twice_sends_once()
    {
        LinkPortalAccount(Tenant);
        RegisterDevice(PortalUser);

        var first = await HandleAsync(Dispatch());
        var second = await HandleAsync(Dispatch());

        Assert.Equal("Accepted", first!.Outcome);
        Assert.Equal("Accepted", second!.Outcome);
        Assert.Single(_sender.Sent);
    }

    [Fact]
    public async Task A_skipped_dispatch_repeats_its_reason_without_sending()
    {
        LinkPortalAccount(Tenant);
        RegisterDevice(PortalUser);

        await HandleAsync(Dispatch(purpose: "Promotion"));
        _preferences.Turn(PortalUser, NotificationCategory.Promotions, enabled: true);
        var again = await HandleAsync(Dispatch(purpose: "Promotion"));

        Assert.Equal(("Skipped", "promotions_push_off"), (again!.Outcome, again.Reason));
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task Push_does_not_fill_the_phone_or_email_variables()
    {
        LinkPortalAccount(Tenant);
        RegisterDevice(PortalUser);

        await HandleAsync(Dispatch(body: "Call {{phone}} or write {{email}}, {{full_name}}"));

        Assert.Equal("Call {{phone}} or write {{email}}, Ana Diaz", Assert.Single(_sender.Sent).Body);
    }

    [Fact]
    public async Task An_old_event_without_recipient_kind_targets_a_user_id_and_counts_as_promotion()
    {
        RegisterDevice(PortalUser);
        var old = Dispatch(recipientKind: null, contactRef: PortalUser.ToString()) with { Purpose = null };

        var withoutOptIn = await HandleAsync(old);
        _preferences.Turn(PortalUser, NotificationCategory.Promotions, enabled: true);
        var optedIn = await HandleAsync(old with { DispatchId = "d-2" });

        Assert.Equal(("Skipped", "promotions_push_off"), (withoutOptIn!.Outcome, withoutOptIn.Reason));
        Assert.Equal("Accepted", optedIn!.Outcome);
        Assert.Equal(PortalUser.ToString(), Assert.Single(_sender.Sent).Data!["recipientUserId"]);
    }

    [Fact]
    public async Task Other_channels_are_ignored()
    {
        var result = await HandleAsync(Dispatch() with { Channel = "Email" });

        Assert.Null(result);
    }

    private sealed class RecordingPushSender : IPushSender
    {
        public List<PushMessage> Sent { get; } = [];

        public Task<Result> SendAsync(PushMessage message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.FromResult(Result.Success());
        }
    }

    // Igual que el repositorio de EF: sin fila manda el valor por defecto de la categoría.
    private sealed class RulePreferences : IUserNotificationPreferenceRepository
    {
        private readonly List<UserNotificationPreference> _rows = [];

        public void Turn(Guid userId, NotificationCategory category, bool enabled) =>
            _rows.Add(
                UserNotificationPreference.Create(Tenant, userId, category, NotificationChannel.Push, enabled).Value
            );

        public Task<bool> IsEnabledAsync(
            Guid tenantId,
            Guid userId,
            NotificationCategory category,
            NotificationChannel channel,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                _rows
                    .LastOrDefault(p =>
                        p.TenantId == tenantId && p.UserId == userId && p.Category == category && p.Channel == channel
                    )
                    ?.Enabled
                    ?? NotificationCategoryRules.DefaultEnabled(category, channel)
            );

        public Task<UserNotificationPreference?> GetAsync(
            Guid tenantId,
            Guid userId,
            NotificationCategory category,
            NotificationChannel channel,
            CancellationToken ct = default
        ) => Task.FromResult<UserNotificationPreference?>(null);

        public Task<IReadOnlyList<UserNotificationPreference>> ListForUserAsync(
            Guid tenantId,
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserNotificationPreference>>(_rows);

        public Task AddAsync(UserNotificationPreference preference, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class InMemorySends : ICampaignDispatchSendRepository
    {
        private readonly List<CampaignDispatchSend> _rows = [];

        public Task<CampaignDispatchSend?> FindAsync(
            Guid tenantId,
            string dispatchId,
            CancellationToken ct = default
        ) => Task.FromResult(_rows.FirstOrDefault(x => x.TenantId == tenantId && x.DispatchId == dispatchId));

        public Task<CampaignDispatchSend?> FindInAppNoticeAsync(
            Guid tenantId,
            Guid sourceEventId,
            CancellationToken ct = default
        ) => Task.FromResult<CampaignDispatchSend?>(null);

        public Task AddAsync(CampaignDispatchSend send, CancellationToken ct = default)
        {
            _rows.Add(send);
            return Task.CompletedTask;
        }
    }

    private sealed class NoSaveUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }
}
