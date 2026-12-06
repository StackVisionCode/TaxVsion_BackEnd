using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Idempotency;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>Idempotency-Key de las escrituras de plataforma contra el SQL Server real: una clave por operador.</summary>
public sealed class AdminIdempotencyStoreIntegrationTests : IAsyncLifetime
{
    private readonly Guid _operator = Guid.NewGuid();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.AdminIdempotencyKeys.Where(k => k.OperatorUserId == _operator).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Same_key_is_claimed_once_and_replays_the_response()
    {
        var now = DateTime.UtcNow;
        var hash = new string('a', 64);
        var first = AdminIdempotencyKey.Begin(_operator, "dmca-1", "POST /storage/admin/x", hash, now);
        var second = AdminIdempotencyKey.Begin(_operator, "dmca-1", "POST /storage/admin/x", hash, now);

        await using (var db = NewContext())
        {
            var store = new EfAdminIdempotencyStore(db);
            Assert.True(await store.TryClaimAsync(first, CancellationToken.None));
            Assert.False(await store.TryClaimAsync(second, CancellationToken.None));
            await store.CompleteAsync(first.Id, 201, "{\"dmcaNoticeId\":\"x\"}", now, CancellationToken.None);
        }

        await using var read = NewContext();
        var saved = await new EfAdminIdempotencyStore(read).FindAsync(_operator, "dmca-1", CancellationToken.None);
        Assert.NotNull(saved);
        Assert.True(saved.IsCompleted);
        Assert.Equal(201, saved.ResponseStatusCode);
    }

    private static CloudStorageDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer(CloudStorageIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
