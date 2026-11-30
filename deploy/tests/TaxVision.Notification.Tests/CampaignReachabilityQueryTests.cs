using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Campaigns.Reachability;
using TaxVision.Notification.Domain.Directory;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;
using TaxVision.Notification.Domain.Recipients;
using TaxVision.Notification.Infrastructure.Persistence;
using TaxVision.Notification.Infrastructure.Persistence.Repositories;

namespace TaxVision.Notification.Tests;

/// <summary>
/// Vista previa de la campaña: por cliente y canal, si le llegaría y, si no, el motivo. Una sola lectura por lote,
/// con la ventana de frescura y el propósito de la campaña.
/// </summary>
public sealed class CampaignReachabilityQueryTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly NotificationDbContext _db = new(
        new DbContextOptionsBuilder<NotificationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
        new NoTenantContext()
    );

    [Fact]
    public async Task Three_clients_get_their_state_from_one_read()
    {
        var withoutAccount = Guid.NewGuid();
        var withoutDevice = AddPortalAccount(Guid.NewGuid());
        var eligible = AddPortalAccount(Guid.NewGuid());
        AddDevice(eligible.UserId, PushPlatform.Web, Now.AddDays(-2));
        await _db.SaveChangesAsync();
        var reader = new CountingReader(new CampaignReachabilityReader(_db));

        var result = await HandleAsync(reader, [withoutAccount, withoutDevice.CustomerId, eligible.CustomerId]);

        Assert.Equal(1, reader.Reads);
        var byId = result.Value.Customers.ToDictionary(c => c.CustomerId);
        Assert.Equal(("no_portal_account", "no_portal_account"), Reasons(byId[withoutAccount]));
        Assert.Equal(("no_device", null), Reasons(byId[withoutDevice.CustomerId]));
        Assert.Equal((null, null), Reasons(byId[eligible.CustomerId]));
        Assert.True(byId[eligible.CustomerId].Push.Reachable && byId[eligible.CustomerId].InApp.Reachable);
    }

    [Fact]
    public async Task Promotion_push_waits_for_the_client_to_turn_it_on()
    {
        var silent = AddPortalAccount(Guid.NewGuid());
        AddDevice(silent.UserId, PushPlatform.Fcm, Now.AddDays(-1));
        var optedIn = AddPortalAccount(Guid.NewGuid());
        AddDevice(optedIn.UserId, PushPlatform.Fcm, Now.AddDays(-1));
        AddPreference(optedIn.UserId, NotificationCategory.Promotions, NotificationChannel.Push, true);
        AddPreference(optedIn.UserId, NotificationCategory.Promotions, NotificationChannel.InApp, false);
        await _db.SaveChangesAsync();

        var result = await HandleAsync(Reader(), [silent.CustomerId, optedIn.CustomerId], purpose: "Promotion");

        var byId = result.Value.Customers.ToDictionary(c => c.CustomerId);
        Assert.Equal(("promotions_push_off", null), Reasons(byId[silent.CustomerId]));
        Assert.Equal((null, "promotions_inapp_off"), Reasons(byId[optedIn.CustomerId]));
    }

    [Fact]
    public async Task Office_updates_respect_the_client_switches()
    {
        var client = AddPortalAccount(Guid.NewGuid());
        AddDevice(client.UserId, PushPlatform.Web, Now);
        AddPreference(client.UserId, NotificationCategory.OfficeUpdates, NotificationChannel.Push, false);
        AddPreference(client.UserId, NotificationCategory.OfficeUpdates, NotificationChannel.InApp, false);
        await _db.SaveChangesAsync();

        var result = await HandleAsync(Reader(), [client.CustomerId]);

        Assert.Equal(("office_updates_push_off", "office_updates_inapp_off"), Reasons(result.Value.Customers[0]));
    }

    [Fact]
    public async Task A_device_outside_the_freshness_window_does_not_count()
    {
        var client = AddPortalAccount(Guid.NewGuid());
        AddDevice(client.UserId, PushPlatform.Web, Now.AddDays(-45));
        await _db.SaveChangesAsync();

        var stale = await HandleAsync(Reader(), [client.CustomerId], deviceMaxIdleDays: 30);
        var wide = await HandleAsync(Reader(), [client.CustomerId], deviceMaxIdleDays: 60);

        Assert.Equal("no_device", stale.Value.Customers[0].Push.Reason);
        Assert.True(wide.Value.Customers[0].Push.Reachable);
    }

    [Fact]
    public async Task An_inactive_user_is_excluded_on_both_channels()
    {
        var client = AddPortalAccount(Guid.NewGuid());
        AddDevice(client.UserId, PushPlatform.Web, Now);
        _db.UserEmailDirectoryEntries.Add(
            UserEmailDirectoryEntry.Create(_tenant, client.UserId, "c@x.com", isActive: false)
        );
        await _db.SaveChangesAsync();

        var result = await HandleAsync(Reader(), [client.CustomerId]);

        Assert.Equal(("user_inactive", "user_inactive"), Reasons(result.Value.Customers[0]));
    }

    [Fact]
    public async Task An_office_without_app_access_reaches_nobody()
    {
        var client = AddPortalAccount(Guid.NewGuid());
        AddDevice(client.UserId, PushPlatform.Web, Now);
        await _db.SaveChangesAsync();

        var result = await HandleAsync(Reader(), [client.CustomerId], access: new NoAppAccess());

        Assert.Equal(("app_access_unavailable", "app_access_unavailable"), Reasons(result.Value.Customers[0]));
    }

    [Fact]
    public async Task More_than_one_batch_is_rejected()
    {
        var ids = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToList();

        var result = await HandleAsync(Reader(), ids);

        Assert.Equal("Notification.Reachability.TooManyCustomers", result.Error.Code);
    }

    private Task<BuildingBlocks.Results.Result<CampaignReachabilityResponse>> HandleAsync(
        ICampaignReachabilityReader reader,
        IReadOnlyList<Guid> customerIds,
        string? purpose = "OfficeUpdate",
        int? deviceMaxIdleDays = 30,
        ITenantAppAccess? access = null
    ) =>
        GetCampaignReachabilityHandler.Handle(
            new GetCampaignReachabilityQuery(_tenant, customerIds, purpose, deviceMaxIdleDays),
            reader,
            access ?? new FullAppAccess(),
            new FixedTime(Now),
            CancellationToken.None
        );

    private CampaignReachabilityReader Reader() => new(_db);

    private CustomerPortalAccountProjection AddPortalAccount(Guid customerId)
    {
        var projection = CustomerPortalAccountProjection.Create(_tenant, customerId, Guid.NewGuid());
        _db.CustomerPortalAccountProjections.Add(projection);
        return projection;
    }

    private void AddDevice(Guid userId, PushPlatform platform, DateTime seenAtUtc) =>
        _db.PushDeviceTokens.Add(
            PushDeviceToken
                .Register(_tenant, userId, platform, Guid.NewGuid().ToString(), null, nowUtc: seenAtUtc)
                .Value
        );

    private void AddPreference(Guid userId, NotificationCategory category, NotificationChannel channel, bool on) =>
        _db.UserNotificationPreferences.Add(
            UserNotificationPreference.Create(_tenant, userId, category, channel, on).Value
        );

    private static (string? Push, string? InApp) Reasons(CustomerReachability customer) =>
        (customer.Push.Reason, customer.InApp.Reason);

    private sealed class CountingReader(ICampaignReachabilityReader inner) : ICampaignReachabilityReader
    {
        public int Reads { get; private set; }

        public Task<IReadOnlyList<PortalReachabilityFacts>> ReadAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> customerIds,
            NotificationCategory category,
            DateTime devicesSeenSinceUtc,
            CancellationToken ct
        )
        {
            Reads++;
            return inner.ReadAsync(tenantId, customerIds, category, devicesSeenSinceUtc, ct);
        }
    }

    private sealed class FullAppAccess : ITenantAppAccess
    {
        public Task<bool> HasAccessAsync(Guid tenantId, string accessKey, CancellationToken ct) =>
            Task.FromResult(true);
    }

    private sealed class NoAppAccess : ITenantAppAccess
    {
        public Task<bool> HasAccessAsync(Guid tenantId, string accessKey, CancellationToken ct) =>
            Task.FromResult(false);
    }

    private sealed class FixedTime(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
