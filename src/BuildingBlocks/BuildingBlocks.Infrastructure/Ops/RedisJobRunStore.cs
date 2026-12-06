using System.Text.Json;
using BuildingBlocks.Platform.Ops;
using StackExchange.Redis;

namespace BuildingBlocks.Infrastructure.Ops;

/// <summary>
/// V2-F8-L01: última corrida de cada job en Redis (una clave JSON por servicio y job, con caducidad) y un índice
/// para que el Gateway las liste. Una entrada del índice cuya clave ya caducó se limpia al leer.
/// </summary>
public sealed class RedisJobRunStore(IConnectionMultiplexer redis) : IJobRunStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<JobRunSnapshot?> GetAsync(string service, string job, CancellationToken ct = default)
    {
        var value = await redis.GetDatabase().StringGetAsync(JobRunKeys.For(service, job));
        return Deserialize(value);
    }

    public async Task SaveAsync(JobRunSnapshot snapshot, TimeSpan timeToLive, CancellationToken ct = default)
    {
        var db = redis.GetDatabase();
        await db.StringSetAsync(
            JobRunKeys.For(snapshot.Service, snapshot.Job),
            JsonSerializer.Serialize(snapshot, Json),
            timeToLive
        );
        await db.SetAddAsync(JobRunKeys.IndexKey, JobRunKeys.IndexMember(snapshot.Service, snapshot.Job));
        await db.KeyExpireAsync(JobRunKeys.IndexKey, timeToLive);
    }

    public async Task<IReadOnlyList<JobRunSnapshot>> ListAsync(CancellationToken ct = default)
    {
        var db = redis.GetDatabase();
        var members = await db.SetMembersAsync(JobRunKeys.IndexKey);
        var result = new List<JobRunSnapshot>(members.Length);
        foreach (var member in members)
        {
            if (!JobRunKeys.TryParseIndexMember(member.ToString(), out var service, out var job))
                continue;
            var snapshot = Deserialize(await db.StringGetAsync(JobRunKeys.For(service, job)));
            if (snapshot is null)
            {
                await db.SetRemoveAsync(JobRunKeys.IndexKey, member);
                continue;
            }
            result.Add(snapshot);
        }

        return result
            .OrderBy(s => s.Service, StringComparer.Ordinal)
            .ThenBy(s => s.Job, StringComparer.Ordinal)
            .ToList();
    }

    private static JobRunSnapshot? Deserialize(RedisValue value)
    {
        if (value.IsNullOrEmpty)
            return null;
        try
        {
            return JsonSerializer.Deserialize<JobRunSnapshot>(value.ToString(), Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
