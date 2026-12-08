using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>Espacio apartado para una operación: una sola vez por operación, se ajusta, se confirma, vence y se libera.</summary>
public sealed class StorageReservationTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _operationId = Guid.NewGuid();
    private readonly FakeStorageLimitRepository _limits = new();
    private readonly FakeStorageReservationRepository _reservations = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    [Fact]
    public async Task Reserving_twice_for_the_same_operation_counts_once()
    {
        var limit = SeedLimit(1_000);

        Assert.True((await ReserveAsync(400)).Granted);
        Assert.True((await ReserveAsync(400)).Granted);

        Assert.Equal(400, limit.ReservedBytes);
        Assert.Single(_reservations.Reservations);
    }

    [Theory]
    [InlineData(600)]
    [InlineData(100)]
    public async Task Reserving_again_adjusts_the_same_reservation(long bytes)
    {
        var limit = SeedLimit(1_000);
        await ReserveAsync(400);

        Assert.True((await ReserveAsync(bytes)).Granted);

        Assert.Equal(bytes, limit.ReservedBytes);
    }

    [Fact]
    public async Task Exactly_at_the_limit_is_granted_and_one_more_byte_says_how_much_is_missing()
    {
        var limit = SeedLimit(1_000);

        Assert.True((await ReserveAsync(1_000)).Granted);
        var refused = await ReserveAsync(1_025);

        Assert.False(refused.Granted);
        Assert.Equal(25, refused.MissingBytes);
        Assert.Equal(1_000, limit.ReservedBytes);
    }

    [Fact]
    public async Task An_office_over_its_limit_is_told_the_real_gap()
    {
        var limit = SeedLimit(1_000);
        limit.Reserve(1_000);
        limit.Commit(1_000);
        limit.ApplyPlan("small", 400, 400);

        Assert.Equal(50, (await ReserveAsync(50)).MissingBytes - (limit.UsedBytes - limit.MaxBytes));
    }

    [Fact]
    public async Task A_suspended_office_is_not_granted_space()
    {
        SeedLimit(1_000).Suspend();

        var response = await ReserveAsync(1);

        Assert.False(response.Granted);
        Assert.True(response.IsSuspended);
    }

    [Fact]
    public async Task Releasing_gives_back_only_what_was_not_used_and_only_once()
    {
        var limit = SeedLimit(1_000);
        await ReserveAsync(500);
        _reservations.Reservations[0].Take(200);
        var released = new StorageReservationReleasedIntegrationEvent
        {
            TenantId = _tenantId,
            ReservationId = _operationId,
        };

        await StorageReservationReleasedConsumer.Handle(released, Closer(Now), default);
        await StorageReservationReleasedConsumer.Handle(released, Closer(Now), default);

        Assert.Equal(200, limit.ReservedBytes);
    }

    [Fact]
    public async Task An_unconfirmed_reservation_expires_in_minutes()
    {
        var limit = SeedLimit(1_000);
        await ReserveAsync(500);

        await ExpireAsync(Now.AddMinutes(29));
        Assert.Equal(500, limit.ReservedBytes);

        await ExpireAsync(Now.AddMinutes(30));
        Assert.Equal(0, limit.ReservedBytes);
    }

    [Fact]
    public async Task A_confirmed_reservation_lasts_for_weeks_but_not_forever()
    {
        var limit = SeedLimit(1_000);
        await ReserveAsync(500);
        await StorageReservationConfirmedConsumer.Handle(
            new StorageReservationConfirmedIntegrationEvent { TenantId = _tenantId, ReservationId = _operationId },
            _reservations,
            _unitOfWork,
            default
        );

        await ExpireAsync(Now.AddDays(60));
        Assert.Equal(500, limit.ReservedBytes);

        await ExpireAsync(Now.AddDays(90));
        Assert.Equal(0, limit.ReservedBytes);
    }

    [Fact]
    public async Task A_closed_operation_that_starts_again_reserves_from_zero()
    {
        var limit = SeedLimit(1_000);
        await ReserveAsync(500);
        await ExpireAsync(Now.AddHours(1));

        Assert.True((await ReserveAsync(300)).Granted);

        Assert.Equal(300, limit.ReservedBytes);
        Assert.Equal(300, Assert.Single(_reservations.Reservations).RemainingBytes);
    }

    [Fact]
    public void A_reserved_file_enters_even_after_a_downgrade_but_its_extra_needs_free_space()
    {
        var limit = SeedLimit(1_000);
        limit.Reserve(800);
        limit.ApplyPlan("small", 100, 100);

        Assert.True(limit.Reserve(300, alreadyReserved: 300).IsSuccess);
        Assert.Equal(800, limit.ReservedBytes);
        Assert.Equal(QuotaErrors.Exceeded, limit.Reserve(301, alreadyReserved: 300).Error);
    }

    private TenantStorageLimit SeedLimit(long maxBytes)
    {
        var limit = TenantStorageLimit.Create(_tenantId, "starter", maxBytes, maxBytes);
        _limits.Seed(limit);
        return limit;
    }

    private async Task<ReserveStorageResponse> ReserveAsync(long bytes) =>
        (
            await ReserveStorageHandler.Handle(
                new ReserveStorageCommand(_tenantId, _operationId, "signature", bytes),
                _limits,
                _reservations,
                new FakeSystemClock(Now),
                _unitOfWork,
                default
            )
        ).Value;

    private Task ExpireAsync(DateTime nowUtc) =>
        ExpireStorageReservationHandler.Handle(
            new ExpireStorageReservationCommand(_tenantId, _operationId),
            Closer(nowUtc),
            default
        );

    private StorageReservationCloser Closer(DateTime nowUtc) =>
        new(_limits, _reservations, new FakeSystemClock(nowUtc), _unitOfWork);
}
