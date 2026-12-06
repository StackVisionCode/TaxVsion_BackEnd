using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Admin.Idempotency;
using TaxVision.Subscription.Domain.Admin;
using TaxVision.Subscription.Infrastructure.Persistence;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>Idempotency-Key del panel contra SQL real: la tabla nueva, el índice único y la respuesta guardada.</summary>
public sealed class AdminIdempotencyKeyIntegrationTests : IAsyncLifetime
{
    private const string Route = "post /admin/subscription/tenants/x/discount";
    private static readonly string BodyHash = new('A', AdminIdempotencyKey.BodyHashLength);
    private readonly Guid _operator = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = SubscriptionIntegrationDb.NewContext(Guid.Empty);
        await db.AdminIdempotencyKeys.Where(k => k.OperatorUserId == _operator).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Completed_key_replays_and_other_body_conflicts()
    {
        Assert.Equal(AdminIdempotencyOutcome.Proceed, (await Begin("key-1", BodyHash)).Outcome);
        await using (var db = SubscriptionIntegrationDb.NewContext(Guid.Empty))
            await Guard(db).CompleteAsync(_operator, Route, "key-1", 200, """{"id":1}""");

        var replay = await Begin("key-1", BodyHash);
        var conflict = await Begin("key-1", new string('B', AdminIdempotencyKey.BodyHashLength));

        Assert.Equal(AdminIdempotencyOutcome.Replay, replay.Outcome);
        Assert.Equal("""{"id":1}""", replay.ResponseBody);
        Assert.Equal("Idempotency.Conflict", conflict.Error!.Code);
    }

    [Fact]
    public async Task The_database_refuses_a_second_reservation_of_the_same_key()
    {
        await using (var db = SubscriptionIntegrationDb.NewContext(Guid.Empty))
        {
            await new AdminIdempotencyKeyRepository(db).AddAsync(Reserve("key-2"));
            await db.SaveChangesAsync();
        }

        await using var other = SubscriptionIntegrationDb.NewContext(Guid.Empty);
        await new AdminIdempotencyKeyRepository(other).AddAsync(Reserve("key-2"));
        await Assert.ThrowsAsync<ConflictException>(() => other.SaveChangesAsync());
    }

    private async Task<AdminIdempotencyDecision> Begin(string key, string bodyHash)
    {
        await using var db = SubscriptionIntegrationDb.NewContext(Guid.Empty);
        return await Guard(db).BeginAsync(_operator, Route, key, bodyHash);
    }

    private static AdminIdempotencyGuard Guard(SubscriptionDbContext db) =>
        new(new AdminIdempotencyKeyRepository(db), db, TimeProvider.System);

    private AdminIdempotencyKey Reserve(string key) =>
        AdminIdempotencyKey.Reserve(_operator, Route, key, BodyHash, DateTime.UtcNow).Value;
}
