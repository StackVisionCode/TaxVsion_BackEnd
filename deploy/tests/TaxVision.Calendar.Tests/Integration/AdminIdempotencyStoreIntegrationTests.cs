using TaxVision.Calendar.Infrastructure.Persistence.Idempotency;
using Xunit;

namespace TaxVision.Calendar.Tests.Integration;

/// <summary>Contra SQL Server: la clave es única por operador y clave, guarda la respuesta y se libera.</summary>
public sealed class AdminIdempotencyStoreIntegrationTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private const string Route = "POST /calendar/platform/booking-pages/x/hosts/y/pause";
    private readonly CalendarTemporaryDatabase _database = new();

    public Task InitializeAsync() => _database.CreateAsync();

    public Task DisposeAsync() => _database.DropAsync();

    [Fact]
    public async Task Second_claim_of_the_same_operator_and_key_is_rejected_until_released()
    {
        var operatorId = Guid.NewGuid();
        var hash = new string('a', 64);
        await using var db = _database.NewContext();
        var store = new EfAdminIdempotencyStore(db);

        var first = AdminIdempotencyKey.Begin(operatorId, "k-1", Route, hash, Now);
        Assert.True(await store.TryClaimAsync(first, CancellationToken.None));
        Assert.False(
            await store.TryClaimAsync(
                AdminIdempotencyKey.Begin(operatorId, "k-1", Route, hash, Now),
                CancellationToken.None
            )
        );
        // Otro operador puede usar la misma clave.
        Assert.True(
            await store.TryClaimAsync(
                AdminIdempotencyKey.Begin(Guid.NewGuid(), "k-1", Route, hash, Now),
                CancellationToken.None
            )
        );

        await store.CompleteAsync(first.Id, 200, "{\"status\":\"Paused\"}", Now, CancellationToken.None);
        var stored = await store.FindAsync(operatorId, "k-1", CancellationToken.None);
        Assert.NotNull(stored);
        Assert.True(stored.IsCompleted);
        Assert.Equal("{\"status\":\"Paused\"}", stored.ResponseJson);
        Assert.Equal(Now.AddHours(24), stored.ExpiresAtUtc);

        await store.ReleaseAsync(first.Id, CancellationToken.None);
        Assert.Null(await store.FindAsync(operatorId, "k-1", CancellationToken.None));
    }
}
