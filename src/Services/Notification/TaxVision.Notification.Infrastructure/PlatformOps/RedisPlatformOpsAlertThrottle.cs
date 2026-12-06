using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TaxVision.Notification.Application.PlatformOps;

namespace TaxVision.Notification.Infrastructure.PlatformOps;

/// <summary>
/// Una alerta por servicio y problema por ventana, entre todas las réplicas (<c>SET NX EX</c>). Sin Redis se deja
/// pasar: el <c>AlertId</c> por ventana igual evita el correo repetido a cada operador.
/// </summary>
internal sealed class RedisPlatformOpsAlertThrottle(
    IConnectionMultiplexer redis,
    ILogger<RedisPlatformOpsAlertThrottle> logger
) : IPlatformOpsAlertThrottle
{
    public async Task<bool> TryAcquireAsync(string service, string problem, TimeSpan window, CancellationToken ct)
    {
        try
        {
            return await redis.GetDatabase().StringSetAsync(Key(service, problem), "1", window, When.NotExists);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis is unavailable; the ops alert for {Service} is not throttled.", service);
            return true;
        }
    }

    public async Task ReleaseAsync(string service, string problem, CancellationToken ct)
    {
        try
        {
            await redis.GetDatabase().KeyDeleteAsync(Key(service, problem));
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "The ops alert window for {Service} could not be released.", service);
        }
    }

    private static RedisKey Key(string service, string problem) =>
        $"taxvision:ops:alerts:{service.ToLowerInvariant()}:{problem}";
}
