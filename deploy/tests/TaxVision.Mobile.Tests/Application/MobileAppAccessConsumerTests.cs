using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Mobile.Application.Access;
using TaxVision.Mobile.Domain.Access;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;

namespace TaxVision.Mobile.Tests.Application;

/// <summary>El evento de derechos alimenta la proyección local con la misma regla que Auth.</summary>
public sealed class MobileAppAccessConsumerTests : IDisposable
{
    private static readonly DateTime Lost = new(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly MobileDbContext _db = new(
        new DbContextOptionsBuilder<MobileDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
        new NoTenant()
    );

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task The_first_event_creates_the_row_with_the_key()
    {
        await ConsumeAsync(1, ("access.client_mobile", "True"));

        var access = await ReadAsync();
        Assert.True(access.ClientMobileAccess);
        Assert.Equal(1, access.RevisionNumber);
    }

    [Fact]
    public void An_absent_key_is_read_as_inherited()
    {
        Assert.Null(MobileAppAccessConsumer.ReadClientMobileAccess(Event(1, ("module.mileage", "True"))));
        Assert.Null(MobileAppAccessConsumer.ReadClientMobileAccess(Event(1, ("access.client_mobile", "maybe"))));
        Assert.False(MobileAppAccessConsumer.ReadClientMobileAccess(Event(1, ("access.client_mobile", "False"))));
    }

    [Fact]
    public async Task Losing_the_key_uses_the_event_date()
    {
        await ConsumeAsync(1, ("access.client_mobile", "True"));

        await ConsumeAsync(2, ("access.client_mobile", "False"));

        Assert.Equal(Lost, (await ReadAsync()).LostAtUtc);
    }

    [Fact]
    public async Task An_older_revision_does_not_overwrite()
    {
        await ConsumeAsync(5, ("access.client_mobile", "True"));

        await ConsumeAsync(4, ("access.client_mobile", "False"));

        var access = await ReadAsync();
        Assert.True(access.ClientMobileAccess);
        Assert.Null(access.LostAtUtc);
    }

    [Fact]
    public async Task Billing_without_access_wins_and_is_not_a_loss()
    {
        await ConsumeAsync(1, ("access.client_mobile", "True"));

        await ConsumeAsync(2, grantsAccess: false, status: "Active", ("access.client_mobile", "False"));
        await ConsumeAsync(3, grantsAccess: null, status: "Suspended", ("access.client_mobile", "False"));
        await ConsumeAsync(4, grantsAccess: null, status: "Expired", ("access.client_mobile", "False"));

        var access = await ReadAsync();
        Assert.True(access.ClientMobileAccess);
        Assert.Null(access.LostAtUtc);
    }

    [Fact]
    public async Task When_access_returns_the_next_event_brings_the_real_values()
    {
        await ConsumeAsync(1, ("access.client_mobile", "True"));
        await ConsumeAsync(2, grantsAccess: false, status: "Suspended", ("access.client_mobile", "False"));

        await ConsumeAsync(3, grantsAccess: true, status: "Active", ("access.client_mobile", "False"));

        Assert.Equal(Lost, (await ReadAsync()).LostAtUtc);
    }

    private Task ConsumeAsync(long revision, params (string Key, string Value)[] values) =>
        ConsumeAsync(revision, true, "Active", values);

    private async Task ConsumeAsync(
        long revision,
        bool? grantsAccess,
        string status,
        params (string Key, string Value)[] values
    )
    {
        await MobileAppAccessConsumer.Handle(
            Event(revision, values) with
            {
                GrantsAccess = grantsAccess,
                SubscriptionStatus = status,
            },
            new MobileAppAccessRepository(_db),
            _db,
            TimeProvider.System,
            new CorrelationContext(),
            NullLogger<MobileAppAccess>.Instance,
            CancellationToken.None
        );
        _db.ChangeTracker.Clear();
    }

    private TenantEntitlementsChangedIntegrationEvent Event(
        long revision,
        params (string Key, string Value)[] values
    ) =>
        new()
        {
            TenantId = _tenant,
            OccurredOn = Lost,
            RevisionNumber = revision,
            ChangedKeys = [],
            PlanCode = "pro",
            SubscriptionStatus = "Active",
            SeatCount = 1,
            AvailableSeatCount = 1,
            EntitlementValues = values.ToDictionary(v => v.Key, v => v.Value),
        };

    private Task<MobileAppAccess> ReadAsync() =>
        _db.MobileAppAccess.IgnoreQueryFilters().SingleAsync(a => a.TenantId == _tenant);

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
