using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Messaging.NotificationIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Email.Sending.Campaign;
using TaxVision.Notification.Application.InApp.Consumers;
using TaxVision.Notification.Domain.Emailing.Campaigns;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;
using TaxVision.Notification.Domain.Recipients;
using TaxVision.Notification.Tests.TestDoubles;

namespace TaxVision.Notification.Tests;

/// <summary>
/// Ejecutor In-App de campañas: un aviso en la bandeja del usuario de portal del cliente, con el kind por propósito,
/// el texto literal del autor, la caducidad y el botón. Informa con la verdad y nunca crea dos avisos.
/// </summary>
public sealed class CampaignInAppDispatchConsumerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly Guid PortalUser = Guid.NewGuid();
    private static readonly Guid Run = Guid.NewGuid();
    private static readonly DateTime ExpiresAt = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

    private readonly InAppPreferences _preferences = new();
    private readonly InMemoryUserEmailDirectoryRepository _directory = new();
    private readonly TestPortalAccounts _portalAccounts = new();
    private readonly InMemorySends _sends = new();
    private readonly AppAccess _appAccess = new();
    private readonly List<InAppNotificationRequestedIntegrationEvent> _published = [];

    private void LinkPortalAccount(Guid tenantId) =>
        _portalAccounts.Rows.Add(CustomerPortalAccountProjection.Create(tenantId, Customer, PortalUser));

    private static CampaignDispatchRequestedIntegrationEvent Dispatch(
        string purpose = "OfficeUpdate",
        string dispatchId = "d-1",
        string? subject = "Office news for {{first_name}}"
    ) =>
        new()
        {
            TenantId = Tenant,
            CorrelationId = "corr",
            CampaignId = Guid.NewGuid(),
            RunId = Run,
            RecipientId = Guid.NewGuid(),
            AttemptNo = 1,
            DispatchId = dispatchId,
            Channel = "InApp",
            ContactRef = Customer.ToString("N"),
            Email = "client@example.com",
            PhoneE164 = "+18095550101",
            RecipientName = "Ana Diaz",
            Subject = subject,
            Body = "Hi {{full_name}}, write {{email}}",
            RecipientKind = "Customer",
            Purpose = purpose,
            ExpiresAtUtc = ExpiresAt,
            InAppAction = "Documents",
        };

    private async Task<CampaignDispatchResultIntegrationEvent?> HandleAsync(
        CampaignDispatchRequestedIntegrationEvent evt
    )
    {
        var harness = new NotificationDispatcherHarness(preferences: _preferences, userDirectory: _directory);
        var result = await CampaignInAppDispatchConsumer.Handle(
            new DispatchCampaignMessage(evt.TenantId, evt),
            harness.Dispatcher,
            TestPlatform.Settings,
            _portalAccounts,
            _appAccess,
            _sends,
            new NoSaveUnitOfWork(),
            new FixedCorrelationContext(),
            CancellationToken.None
        );
        _published.AddRange(harness.Publisher.Published.OfType<InAppNotificationRequestedIntegrationEvent>());
        return result;
    }

    [Fact]
    public async Task A_client_without_portal_account_is_skipped()
    {
        var result = await HandleAsync(Dispatch());

        Assert.Equal(("Skipped", "no_portal_account"), (result!.Outcome, result.Reason));
        Assert.Empty(_published);
    }

    [Fact]
    public async Task A_dispatch_that_is_not_a_customer_is_skipped()
    {
        var result = await HandleAsync(Dispatch() with { RecipientKind = null, ContactRef = "manual" });

        Assert.Equal(("Skipped", "no_customer_account"), (result!.Outcome, result.Reason));
    }

    [Fact]
    public async Task An_office_update_lands_in_the_portal_user_inbox_with_the_author_text()
    {
        LinkPortalAccount(Tenant);

        var evt = Dispatch();
        var result = await HandleAsync(evt);

        Assert.Equal("Accepted", result!.Outcome);
        var notice = Assert.Single(_published);
        Assert.Equal(("campaign.office_update", PortalUser), (notice.Kind, notice.RecipientUserId));
        Assert.Equal("Office news for Ana", notice.FallbackTitle);
        Assert.Equal("Hi Ana Diaz, write {{email}}", notice.FallbackBody);
        Assert.Equal(CampaignInAppNoticeId.For(Run, Customer), notice.SourceEventId);
        Assert.Equal(ExpiresAt, notice.ExpiresAtUtc);
        Assert.Equal("Documents", notice.ResourceContext["campaignAction"]);
        Assert.Equal(evt.CampaignId.ToString(), notice.ResourceId);
        Assert.Equal(notice.SourceEventId.ToString(), result.ProviderRef);
    }

    [Fact]
    public async Task A_promotion_uses_its_own_kind()
    {
        LinkPortalAccount(Tenant);

        var result = await HandleAsync(Dispatch(purpose: "Promotion") with { InAppAction = null });

        Assert.Equal("Accepted", result!.Outcome);
        var notice = Assert.Single(_published);
        Assert.Equal("campaign.promotion", notice.Kind);
        Assert.False(notice.ResourceContext.ContainsKey("campaignAction"));
    }

    [Theory]
    [InlineData("OfficeUpdate", NotificationCategory.OfficeUpdates, "office_updates_inapp_off")]
    [InlineData("Promotion", NotificationCategory.Promotions, "promotions_inapp_off")]
    public async Task In_app_turned_off_is_skipped_with_its_reason(
        string purpose,
        NotificationCategory category,
        string reason
    )
    {
        LinkPortalAccount(Tenant);
        _preferences.TurnOff(PortalUser, category);

        var result = await HandleAsync(Dispatch(purpose: purpose));

        Assert.Equal(("Skipped", reason), (result!.Outcome, result.Reason));
        Assert.Empty(_published);
    }

    [Fact]
    public async Task An_inactive_portal_user_is_skipped()
    {
        LinkPortalAccount(Tenant);
        _directory.Seed(Tenant, PortalUser, "client@example.com", isActive: false);

        var result = await HandleAsync(Dispatch());

        Assert.Equal(("Skipped", "user_inactive"), (result!.Outcome, result.Reason));
        Assert.Empty(_published);
    }

    [Fact]
    public async Task An_office_without_portal_or_app_access_is_skipped()
    {
        LinkPortalAccount(Tenant);
        _appAccess.Denied.UnionWith([PushPlatformAccess.ClientPortal, PushPlatformAccess.ClientMobile]);

        var result = await HandleAsync(Dispatch());

        Assert.Equal(("Skipped", "app_access_unavailable"), (result!.Outcome, result.Reason));
        Assert.Empty(_published);
    }

    [Fact]
    public async Task The_mobile_app_alone_is_enough_access()
    {
        LinkPortalAccount(Tenant);
        _appAccess.Denied.Add(PushPlatformAccess.ClientPortal);

        var result = await HandleAsync(Dispatch());

        Assert.Equal("Accepted", result!.Outcome);
    }

    [Fact]
    public async Task The_same_dispatch_twice_publishes_once()
    {
        LinkPortalAccount(Tenant);

        var first = await HandleAsync(Dispatch());
        var second = await HandleAsync(Dispatch());

        Assert.Equal(("Accepted", "Accepted"), (first!.Outcome, second!.Outcome));
        Assert.Single(_published);
    }

    [Fact]
    public async Task Another_attempt_of_the_same_unit_reuses_the_notice_id()
    {
        LinkPortalAccount(Tenant);

        await HandleAsync(Dispatch());
        await HandleAsync(Dispatch(dispatchId: "d-2") with { AttemptNo = 2 });

        Assert.Equal(2, _published.Count);
        Assert.Equal(_published[0].SourceEventId, _published[1].SourceEventId);
    }

    [Fact]
    public async Task Without_a_title_the_office_brand_is_used()
    {
        LinkPortalAccount(Tenant);

        await HandleAsync(Dispatch(subject: null));

        Assert.Equal(TestPlatform.Settings.Current.BrandName, Assert.Single(_published).FallbackTitle);
    }

    [Fact]
    public async Task The_reservation_keeps_the_run_to_report_a_later_rejection()
    {
        LinkPortalAccount(Tenant);

        var evt = Dispatch();
        await HandleAsync(evt);

        var send = await _sends.FindInAppNoticeAsync(Tenant, CampaignInAppNoticeId.For(Run, Customer));
        Assert.Equal((evt.CampaignId, Run, "d-1"), (send!.CampaignId, send.RunId, send.DispatchId));
        Assert.Equal(CampaignDispatchSendStatus.Accepted, send.Status);
    }

    [Fact]
    public async Task Other_channels_are_ignored()
    {
        Assert.Null(await HandleAsync(Dispatch() with { Channel = "Push" }));
    }

    private sealed class AppAccess : ITenantAppAccess
    {
        public HashSet<string> Denied { get; } = [];

        public Task<bool> HasAccessAsync(Guid tenantId, string accessKey, CancellationToken ct) =>
            Task.FromResult(!Denied.Contains(accessKey));
    }

    // Igual que el repositorio de EF: sin fila manda el valor por defecto de la categoría.
    private sealed class InAppPreferences : IUserNotificationPreferenceRepository
    {
        private readonly List<UserNotificationPreference> _rows = [];

        public void TurnOff(Guid userId, NotificationCategory category) =>
            _rows.Add(
                UserNotificationPreference.Create(Tenant, userId, category, NotificationChannel.InApp, false).Value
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
        ) =>
            Task.FromResult(
                _rows.LastOrDefault(x => x.TenantId == tenantId && x.ProviderMessageId == sourceEventId.ToString())
            );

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
