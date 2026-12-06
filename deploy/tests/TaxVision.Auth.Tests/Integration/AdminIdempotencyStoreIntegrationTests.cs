using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Idempotency;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>V2-F3-L05 contra SQL Server: la clave es única por operador y clave, guarda la respuesta y se libera.</summary>
public sealed class AdminIdempotencyStoreIntegrationTests
{
    private const string Route = "POST /auth/onboarding/admin/0f8fad5b-d9cb-469f-a165-70867728950e/cancel-and-refund";
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Second_claim_of_the_same_operator_and_key_is_rejected_until_released()
    {
        var operatorId = Guid.NewGuid();
        var otherOperator = Guid.NewGuid();
        var hash = new string('a', 64);
        await using var db = CreateContext();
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
        var other = AdminIdempotencyKey.Begin(otherOperator, "k-1", Route, hash, Now);
        Assert.True(await store.TryClaimAsync(other, CancellationToken.None));

        await store.CompleteAsync(first.Id, 200, "{\"refunded\":true}", Now, CancellationToken.None);
        var stored = await store.FindAsync(operatorId, "k-1", CancellationToken.None);
        Assert.NotNull(stored);
        Assert.True(stored.IsCompleted);
        Assert.Equal("{\"refunded\":true}", stored.ResponseJson);
        Assert.Equal(Now.AddHours(24), stored.ExpiresAtUtc);

        await store.ReleaseAsync(first.Id, CancellationToken.None);
        await store.ReleaseAsync(other.Id, CancellationToken.None);
        Assert.Null(await store.FindAsync(operatorId, "k-1", CancellationToken.None));
    }

    private static AuthDbContext CreateContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
