using TaxVision.Wallet.Infrastructure.Persistence.Idempotency;
using Xunit;

namespace TaxVision.Wallet.Tests.Integration;

/// <summary>Contra SQL Server: la clave es única por operador y clave, guarda la respuesta y se libera.</summary>
public sealed class AdminIdempotencyStoreIntegrationTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Second_claim_of_the_same_operator_and_key_is_rejected_until_released()
    {
        var operatorId = Guid.NewGuid();
        var hash = new string('a', 64);
        await using var db = WalletTestDatabase.NewContext(Guid.NewGuid());
        var store = new EfAdminIdempotencyStore(db);

        var first = AdminIdempotencyKey.Begin(operatorId, "k-1", "POST /wallet/pricing/publish", hash, Now);
        Assert.True(await store.TryClaimAsync(first, CancellationToken.None));
        Assert.False(
            await store.TryClaimAsync(
                AdminIdempotencyKey.Begin(operatorId, "k-1", "POST /wallet/pricing/publish", hash, Now),
                CancellationToken.None
            )
        );
        // Otro operador puede usar la misma clave.
        Assert.True(
            await store.TryClaimAsync(
                AdminIdempotencyKey.Begin(Guid.NewGuid(), "k-1", "POST /wallet/pricing/publish", hash, Now),
                CancellationToken.None
            )
        );

        await store.CompleteAsync(first.Id, 200, "{\"version\":1}", Now, CancellationToken.None);
        var stored = await store.FindAsync(operatorId, "k-1", CancellationToken.None);
        Assert.NotNull(stored);
        Assert.True(stored.IsCompleted);
        Assert.Equal("{\"version\":1}", stored.ResponseJson);
        Assert.Equal(Now.AddHours(24), stored.ExpiresAtUtc);

        await store.ReleaseAsync(first.Id, CancellationToken.None);
        Assert.Null(await store.FindAsync(operatorId, "k-1", CancellationToken.None));
    }
}
