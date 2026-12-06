using BuildingBlocks.Infrastructure.Ops;
using BuildingBlocks.Platform.Ops;
using StackExchange.Redis;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Integration;

/// <summary>
/// <see cref="RedisJobRunStore"/> contra el Redis local: guarda con caducidad, lista por el índice y limpia del
/// índice la entrada cuya clave ya no existe. Usa un servicio de prueba y lo borra al terminar.
/// </summary>
public sealed class RedisJobRunStoreIntegrationTests : IAsyncLifetime
{
    private readonly string _service = $"bbtest-{Guid.NewGuid():N}";
    private ConnectionMultiplexer _redis = null!;

    public async Task InitializeAsync() =>
        _redis = await ConnectionMultiplexer.ConnectAsync(LocalBrokers.RedisConnectionString);

    public async Task DisposeAsync()
    {
        var db = _redis.GetDatabase();
        foreach (var job in new[] { "sweep", "gone" })
        {
            await db.KeyDeleteAsync(JobRunKeys.For(_service, job));
            await db.SetRemoveAsync(JobRunKeys.IndexKey, JobRunKeys.IndexMember(_service, job));
        }
        await _redis.DisposeAsync();
    }

    [Fact]
    public async Task Saves_with_expiry_and_lists_through_the_index()
    {
        var store = new RedisJobRunStore(_redis);
        var now = DateTimeOffset.UtcNow;
        var snapshot = new JobRunSnapshot(_service, "sweep", now, now, 12, JobRunOutcome.Failed, "X", 2, null);

        await store.SaveAsync(snapshot, TimeSpan.FromMinutes(5));

        var stored = await store.GetAsync(_service, "sweep");
        Assert.Equal(snapshot, stored);
        var ttl = await _redis.GetDatabase().KeyTimeToLiveAsync(JobRunKeys.For(_service, "sweep"));
        Assert.InRange(ttl!.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
        Assert.Contains(await store.ListAsync(), s => s.Service == _service && s.Job == "sweep");
    }

    [Fact]
    public async Task An_expired_run_leaves_the_index()
    {
        var store = new RedisJobRunStore(_redis);
        var now = DateTimeOffset.UtcNow;
        await store.SaveAsync(
            new JobRunSnapshot(_service, "gone", now, now, 1, JobRunOutcome.Succeeded, null, 0, now),
            TimeSpan.FromMinutes(5)
        );
        await _redis.GetDatabase().KeyDeleteAsync(JobRunKeys.For(_service, "gone"));

        Assert.DoesNotContain(await store.ListAsync(), s => s.Service == _service);
        Assert.False(
            await _redis.GetDatabase().SetContainsAsync(JobRunKeys.IndexKey, JobRunKeys.IndexMember(_service, "gone"))
        );
    }
}
