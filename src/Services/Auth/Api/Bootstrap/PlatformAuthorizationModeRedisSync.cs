using BuildingBlocks.Infrastructure.Hosting;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.AuthorizationMode;

namespace TaxVision.Auth.Api.Bootstrap;

/// <summary>
/// V2-F1-L13: al arrancar, reescribe en Redis el modo guardado en la base (solo si su versión es mayor). Cubre un
/// Redis vaciado o un evento perdido. Si falla, avisa y no detiene el arranque.
/// </summary>
public sealed class PlatformAuthorizationModeRedisSync(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<PlatformAuthorizationModeRedisSync> logger
) : DeferredStartupHostedService(lifetime, logger)
{
    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var policy = await scope
                .ServiceProvider.GetRequiredService<IPlatformAuthorizationPolicyRepository>()
                .GetReadOnlyAsync(cancellationToken);
            if (policy is null)
                return;

            var written = await scope
                .ServiceProvider.GetRequiredService<IPlatformAuthorizationModeStore>()
                .WriteIfNewerAsync(PlatformAuthorizationModeHandlers.ToSnapshot(policy), cancellationToken);
            if (written)
                logger.LogInformation(
                    "PlatformAuthorizationModeRedisSync: wrote platform authorization mode version {Version}.",
                    policy.Version
                );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "PlatformAuthorizationModeRedisSync: could not sync the platform authorization mode."
            );
        }
    }
}
