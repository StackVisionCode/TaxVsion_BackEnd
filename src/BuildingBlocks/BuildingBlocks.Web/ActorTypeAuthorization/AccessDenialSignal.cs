using BuildingBlocks.Infrastructure.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

/// <summary>SP-37: señal de un 403 de un usuario con sesión, para la alerta de accesos denegados de Auth.</summary>
public interface IAccessDenialSignal
{
    void Record(Guid tenantId, Guid userId);
}

/// <summary>
/// Cuenta el 403 en el cubo del minuto, sin esperar a Redis. Sin Redis registrado no hace nada; un fallo de Redis se
/// registra y no toca la respuesta.
/// </summary>
public sealed class RedisAccessDenialSignal(IServiceProvider services, ILogger<RedisAccessDenialSignal> logger)
    : IAccessDenialSignal
{
    public void Record(Guid tenantId, Guid userId)
    {
        try
        {
            var redis = services.GetService<IConnectionMultiplexer>();
            if (redis is null)
                return;

            var key = AccessDenialBuckets.KeyFor(DateTime.UtcNow);
            var db = redis.GetDatabase();
            db.HashIncrement(key, AccessDenialBuckets.Field(tenantId, userId), 1, CommandFlags.FireAndForget);
            db.KeyExpire(key, AccessDenialBuckets.BucketLifetime, CommandFlags.FireAndForget);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record the access denial signal.");
        }
    }
}
