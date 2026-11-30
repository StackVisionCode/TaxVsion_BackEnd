using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Mobile.Application.Access;
using TaxVision.Mobile.Domain.Access;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;

namespace TaxVision.Mobile.Tests.Application;

/// <summary>
/// La puerta de la app en Mobile: en gracia se sincroniza lo previo a la pérdida y se rechaza lo nuevo con
/// <c>state = Grace</c>; tras la gracia, nada. El modo de la política decide si se mide o se deniega.
/// </summary>
public sealed class TripsAccessGateTests : IDisposable
{
    private static readonly DateTime Lost = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly FixedClock _clock = new(Lost.AddDays(2));
    private readonly FixedMode _mode = new(MobileAppAccessMode.Enforce);
    private readonly MobileDbContext _db = new(
        new DbContextOptionsBuilder<MobileDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
        new NoTenant()
    );

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Without_a_projection_everything_is_allowed()
    {
        var gate = Gate();

        Assert.True((await gate.CanReadAsync(_tenant, default)).IsSuccess);
        Assert.True((await gate.CanStartTripAsync(_tenant, _clock.UtcNow, default)).IsSuccess);
        Assert.True((await gate.CanManageVehiclesAsync(_tenant, default)).IsSuccess);
    }

    [Fact]
    public async Task In_grace_a_trip_started_before_the_loss_is_accepted()
    {
        await LoseTheAppAsync();

        var result = await Gate().CanStartTripAsync(_tenant, Lost.AddMinutes(-30), default);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task In_grace_a_new_trip_is_rejected_with_the_grace_state()
    {
        await LoseTheAppAsync();

        var result = await Gate().CanStartTripAsync(_tenant, _clock.UtcNow, default);

        AssertRejected(result, "Grace");
        Assert.Equal(Lost.AddDays(30), result.Error.Params!["graceEndsAtUtc"]);
    }

    [Fact]
    public async Task In_grace_a_previous_trip_keeps_syncing_and_a_newer_one_does_not()
    {
        var before = await AddTripAsync(Lost.AddHours(-2));
        var after = await AddTripAsync(Lost.AddHours(2));
        await LoseTheAppAsync();
        var gate = Gate();

        Assert.True((await gate.CanSyncTripAsync(_tenant, _customer, before, default)).IsSuccess);
        AssertRejected(await gate.CanSyncTripAsync(_tenant, _customer, after, default), "Grace");
    }

    [Fact]
    public async Task In_grace_reads_pass_and_vehicles_are_read_only()
    {
        await LoseTheAppAsync();
        var gate = Gate();

        Assert.True((await gate.CanReadAsync(_tenant, default)).IsSuccess);
        AssertRejected(await gate.CanManageVehiclesAsync(_tenant, default), "Grace");
    }

    [Fact]
    public async Task After_the_grace_nothing_passes()
    {
        var before = await AddTripAsync(Lost.AddHours(-2));
        await LoseTheAppAsync();
        _clock.UtcNow = Lost.AddDays(31);
        var gate = Gate();

        AssertRejected(await gate.CanReadAsync(_tenant, default), "NotIncluded");
        AssertRejected(await gate.CanSyncTripAsync(_tenant, _customer, before, default), "NotIncluded");
        AssertRejected(await gate.CanStartTripAsync(_tenant, Lost.AddHours(-1), default), "NotIncluded");
    }

    [Fact]
    public async Task Measure_lets_everything_through()
    {
        await LoseTheAppAsync();
        _clock.UtcNow = Lost.AddDays(31);
        _mode.Mode = MobileAppAccessMode.Measure;

        Assert.True((await Gate().CanReadAsync(_tenant, default)).IsSuccess);
    }

    [Fact]
    public async Task Off_does_not_even_read_the_projection()
    {
        await LoseTheAppAsync();
        _clock.UtcNow = Lost.AddDays(31);
        _mode.Mode = MobileAppAccessMode.Off;

        Assert.True((await Gate().CanStartTripAsync(_tenant, _clock.UtcNow, default)).IsSuccess);
    }

    private MobileAppAccessGate Gate() =>
        new(
            new MobileAppAccessRepository(_db),
            _mode,
            new TripRepository(_db),
            _clock,
            NullLogger<MobileAppAccessGate>.Instance
        );

    private async Task LoseTheAppAsync()
    {
        var access = MobileAppAccess.Create(_tenant, Lost.AddDays(-10));
        access.ApplyEntitlement(true, 1, true, Lost.AddDays(-10), Lost.AddDays(-10));
        access.ApplyEntitlement(false, 2, true, Lost, Lost);
        _db.MobileAppAccess.Add(access);
        await _db.SaveChangesAsync();
    }

    private async Task<Guid> AddTripAsync(DateTime startedAt)
    {
        var trip = Trip.Start(
            _tenant,
            _customer,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "ABC",
            "business",
            null,
            startedAt,
            new GpsSample(0, startedAt, 40, -74, 5, null, null, null),
            startedAt
        ).Value;
        _db.Trips.Add(trip);
        await _db.SaveChangesAsync();
        return trip.Id;
    }

    private static void AssertRejected(Result result, string state)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(MobileAppAccessErrors.Code, result.Error.Code);
        Assert.Equal(state, result.Error.Params!["state"]);
    }

    private sealed class FixedMode(MobileAppAccessMode mode) : IMobileAppAccessModeReader
    {
        public MobileAppAccessMode Mode { get; set; } = mode;

        public Task<MobileAppAccessMode> GetAsync(CancellationToken ct) => Task.FromResult(Mode);

        public void Invalidate() { }
    }

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public DateTime UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => new(UtcNow);
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
