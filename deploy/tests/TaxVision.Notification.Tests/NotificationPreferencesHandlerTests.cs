using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Notifications.Preferences;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Tests;

public sealed class NotificationPreferencesHandlerTests
{
    [Fact]
    public async Task Get_returns_the_full_category_by_channel_grid_with_defaults()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var repository = new InMemoryUserNotificationPreferenceRepository();

        var result = await GetNotificationPreferencesHandler.Handle(
            new GetNotificationPreferencesQuery(tenantId, userId),
            repository,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        // El staff no recibe campañas: sus categorías no salen en su pantalla.
        var categories = Enum.GetValues<NotificationCategory>()
            .Count(c => !NotificationCategoryRules.IsCustomerManaged(c));
        var channels = Enum.GetValues<NotificationChannel>().Length;
        Assert.Equal(categories * channels, result.Value.Count);
        Assert.All(result.Value, item => Assert.True(item.Enabled));
        Assert.All(
            result.Value.Where(item => item.Category == NotificationCategory.AccountSecurity),
            item => Assert.True(item.Locked)
        );
        Assert.All(
            result.Value.Where(item => item.Category != NotificationCategory.AccountSecurity),
            item => Assert.False(item.Locked)
        );
    }

    [Fact]
    public async Task Get_reflects_an_explicit_opt_out_for_its_own_category_and_channel_only()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var repository = new InMemoryUserNotificationPreferenceRepository();
        await repository.AddAsync(
            UserNotificationPreference
                .Create(tenantId, userId, NotificationCategory.StorageAndQuota, NotificationChannel.Email, false)
                .Value
        );

        var result = await GetNotificationPreferencesHandler.Handle(
            new GetNotificationPreferencesQuery(tenantId, userId),
            repository,
            CancellationToken.None
        );

        var disabled = result.Value.Single(item =>
            item.Category == NotificationCategory.StorageAndQuota && item.Channel == NotificationChannel.Email
        );
        Assert.False(disabled.Enabled);

        var stillEnabled = result.Value.Single(item =>
            item.Category == NotificationCategory.StorageAndQuota && item.Channel == NotificationChannel.InApp
        );
        Assert.True(stillEnabled.Enabled);
    }

    [Fact]
    public async Task Set_fails_for_a_locked_category()
    {
        var repository = new InMemoryUserNotificationPreferenceRepository();
        var unitOfWork = new NoOpUnitOfWork();

        var result = await SetNotificationPreferenceHandler.Handle(
            new SetNotificationPreferenceCommand(
                Guid.NewGuid(),
                Guid.NewGuid(),
                NotificationCategory.AccountSecurity,
                NotificationChannel.Email,
                false
            ),
            repository,
            unitOfWork,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("UserNotificationPreference.CategoryLocked", result.Error.Code);
        Assert.Equal(0, unitOfWork.SaveCount);
    }

    // F3-06 (CA-22): las campañas de la oficina las decide el cliente, no el personal.
    [Theory]
    [InlineData(NotificationCategory.OfficeUpdates)]
    [InlineData(NotificationCategory.Promotions)]
    public async Task Staff_cannot_set_a_category_that_belongs_to_the_client(NotificationCategory category)
    {
        var unitOfWork = new NoOpUnitOfWork();

        var result = await SetNotificationPreferenceHandler.Handle(
            new SetNotificationPreferenceCommand(
                Guid.NewGuid(),
                Guid.NewGuid(),
                category,
                NotificationChannel.Email,
                false
            ),
            new InMemoryUserNotificationPreferenceRepository(),
            unitOfWork,
            CancellationToken.None
        );

        Assert.Equal(SetNotificationPreferenceHandler.NotAvailable, result.Error);
        Assert.Equal(0, unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Set_updates_an_existing_row_instead_of_duplicating_it()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var repository = new InMemoryUserNotificationPreferenceRepository();
        var unitOfWork = new NoOpUnitOfWork();

        await SetNotificationPreferenceHandler.Handle(
            new SetNotificationPreferenceCommand(
                tenantId,
                userId,
                NotificationCategory.Billing,
                NotificationChannel.Push,
                false
            ),
            repository,
            unitOfWork,
            CancellationToken.None
        );
        await SetNotificationPreferenceHandler.Handle(
            new SetNotificationPreferenceCommand(
                tenantId,
                userId,
                NotificationCategory.Billing,
                NotificationChannel.Push,
                true
            ),
            repository,
            unitOfWork,
            CancellationToken.None
        );

        var stored = await repository.ListForUserAsync(tenantId, userId, CancellationToken.None);
        var row = Assert.Single(stored);
        Assert.True(row.Enabled);
    }

    [Fact]
    public async Task Sms_cells_are_not_available_for_staff()
    {
        var items = await StaffGridAsync();

        Assert.All(
            items.Where(item => item.Channel == NotificationChannel.Sms && !item.Locked),
            item => Assert.False(item.Available, $"{item.Category} x Sms")
        );
    }

    [Fact]
    public async Task Billing_push_is_not_available()
    {
        var items = await StaffGridAsync();

        var cell = items.Single(item =>
            item.Category == NotificationCategory.Billing && item.Channel == NotificationChannel.Push
        );
        Assert.False(cell.Available);
        Assert.True(Cell(items, NotificationCategory.Billing, NotificationChannel.Email).Available);
    }

    [Fact]
    public async Task Locked_cells_stay_locked_and_available()
    {
        var items = await StaffGridAsync();

        Assert.All(
            items.Where(item => item.Category == NotificationCategory.AccountSecurity),
            item =>
            {
                Assert.True(item.Locked);
                Assert.True(item.Available);
            }
        );
    }

    [Fact]
    public void Availability_follows_the_catalog()
    {
        var query = new GetNotificationPreferencesQuery(Guid.NewGuid(), Guid.NewGuid());
        var before = GetNotificationPreferencesHandler.Build(query, [], new NotificationPreferenceAvailability([]));
        Assert.False(Cell(before, NotificationCategory.Reminders, NotificationChannel.Sms).Available);

        // Un kind ficticio con SMS no obligatorio, dirigido al staff, enciende esa celda.
        var fictitious = new NotificationCatalogEntry(
            "test.reminder_sms",
            NotificationCatalogCategory.Work,
            NotificationPriority.Normal,
            NotificationRecipientPolicy.ExplicitUser,
            new HashSet<NotificationChannel> { NotificationChannel.Sms },
            false,
            "notif.test.reminder_sms.title",
            null,
            NotificationResourceType.Reminder,
            NotificationAction.Open,
            NotificationCategory.Reminders
        );
        var after = GetNotificationPreferencesHandler.Build(
            query,
            [],
            new NotificationPreferenceAvailability([fictitious])
        );

        var cell = Cell(after, NotificationCategory.Reminders, NotificationChannel.Sms);
        Assert.True(cell.Available);
        Assert.Equal(["reminder"], cell.Covers);
    }

    [Fact]
    public async Task Portal_account_cannot_change_preferences()
    {
        var repository = new InMemoryUserNotificationPreferenceRepository();
        var unitOfWork = new NoOpUnitOfWork();

        var set = await SetNotificationPreferenceHandler.Handle(
            new SetNotificationPreferenceCommand(
                Guid.NewGuid(),
                Guid.NewGuid(),
                NotificationCategory.Billing,
                NotificationChannel.Email,
                false,
                PreferenceAudience.CustomerPortal
            ),
            repository,
            unitOfWork,
            CancellationToken.None
        );
        var get = await GetNotificationPreferencesHandler.Handle(
            new GetNotificationPreferencesQuery(Guid.NewGuid(), Guid.NewGuid(), PreferenceAudience.CustomerPortal),
            repository,
            CancellationToken.None
        );

        Assert.True(set.IsFailure);
        Assert.Equal("Notification.Preferences.NotAvailable", set.Error.Code);
        Assert.Equal(0, unitOfWork.SaveCount);
        // Solo ve las categorías de las campañas de su oficina.
        Assert.All(get.Value, item => Assert.True(NotificationCategoryRules.IsCustomerManaged(item.Category)));
    }

    [Fact]
    public async Task Portal_sees_the_campaign_categories_with_their_defaults()
    {
        var get = await GetNotificationPreferencesHandler.Handle(
            new GetNotificationPreferencesQuery(Guid.NewGuid(), Guid.NewGuid(), PreferenceAudience.CustomerPortal),
            new InMemoryUserNotificationPreferenceRepository(),
            CancellationToken.None
        );

        var items = get.Value;
        Assert.Equal(
            [NotificationCategory.OfficeUpdates, NotificationCategory.Promotions],
            items.Select(item => item.Category).Distinct().Order().ToArray()
        );
        Assert.True(Cell(items, NotificationCategory.OfficeUpdates, NotificationChannel.Push).Enabled);
        Assert.True(Cell(items, NotificationCategory.OfficeUpdates, NotificationChannel.Push).Available);
        Assert.False(Cell(items, NotificationCategory.Promotions, NotificationChannel.Push).Enabled);
        Assert.True(Cell(items, NotificationCategory.Promotions, NotificationChannel.Push).Available);
        Assert.True(Cell(items, NotificationCategory.Promotions, NotificationChannel.InApp).Enabled);
        // Con las campañas In-App, las dos categorías ofrecen el canal.
        Assert.True(Cell(items, NotificationCategory.OfficeUpdates, NotificationChannel.InApp).Available);
        Assert.True(Cell(items, NotificationCategory.Promotions, NotificationChannel.InApp).Available);
        Assert.All(items, item => Assert.False(item.Locked));
    }

    [Fact]
    public async Task Portal_can_turn_promotions_push_on()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var repository = new InMemoryUserNotificationPreferenceRepository();

        var set = await SetNotificationPreferenceHandler.Handle(
            new SetNotificationPreferenceCommand(
                tenantId,
                userId,
                NotificationCategory.Promotions,
                NotificationChannel.Push,
                true,
                PreferenceAudience.CustomerPortal
            ),
            repository,
            new NoOpUnitOfWork(),
            CancellationToken.None
        );
        var get = await GetNotificationPreferencesHandler.Handle(
            new GetNotificationPreferencesQuery(tenantId, userId, PreferenceAudience.CustomerPortal),
            repository,
            CancellationToken.None
        );

        Assert.True(set.IsSuccess);
        Assert.True(Cell(get.Value, NotificationCategory.Promotions, NotificationChannel.Push).Enabled);
    }

    private static async Task<IReadOnlyList<NotificationPreferenceItem>> StaffGridAsync()
    {
        var result = await GetNotificationPreferencesHandler.Handle(
            new GetNotificationPreferencesQuery(Guid.NewGuid(), Guid.NewGuid()),
            new InMemoryUserNotificationPreferenceRepository(),
            CancellationToken.None
        );
        return result.Value;
    }

    private static NotificationPreferenceItem Cell(
        IReadOnlyList<NotificationPreferenceItem> items,
        NotificationCategory category,
        NotificationChannel channel
    ) => items.Single(item => item.Category == category && item.Channel == channel);

    private sealed class InMemoryUserNotificationPreferenceRepository : IUserNotificationPreferenceRepository
    {
        private readonly List<UserNotificationPreference> _preferences = new();

        public Task<bool> IsEnabledAsync(
            Guid tenantId,
            Guid userId,
            NotificationCategory category,
            NotificationChannel channel,
            CancellationToken ct = default
        )
        {
            var match = Find(tenantId, userId, category, channel);
            return Task.FromResult(match?.Enabled ?? true);
        }

        public Task<UserNotificationPreference?> GetAsync(
            Guid tenantId,
            Guid userId,
            NotificationCategory category,
            NotificationChannel channel,
            CancellationToken ct = default
        ) => Task.FromResult(Find(tenantId, userId, category, channel));

        public Task<IReadOnlyList<UserNotificationPreference>> ListForUserAsync(
            Guid tenantId,
            Guid userId,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<UserNotificationPreference>>(
                _preferences.Where(p => p.TenantId == tenantId && p.UserId == userId).ToList()
            );

        public Task AddAsync(UserNotificationPreference preference, CancellationToken ct = default)
        {
            _preferences.Add(preference);
            return Task.CompletedTask;
        }

        private UserNotificationPreference? Find(
            Guid tenantId,
            Guid userId,
            NotificationCategory category,
            NotificationChannel channel
        ) =>
            _preferences.FirstOrDefault(p =>
                p.TenantId == tenantId && p.UserId == userId && p.Category == category && p.Channel == channel
            );
    }

    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        public int SaveCount { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            SaveCount++;
            return Task.FromResult(0);
        }
    }
}
