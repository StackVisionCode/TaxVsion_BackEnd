using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxVision.Notification.Infrastructure.Push;

/// <summary>F3-01 (CA-21): al arrancar, cifra los tokens push que quedaron en claro. Una sola pasada.</summary>
public sealed class PushTokenEncryptionJob(IServiceScopeFactory scopes, ILogger<PushTokenEncryptionJob> logger)
    : BackgroundService
{
    private const int BatchSize = 500;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<PushTokenEncryptionStore>();
            var moved = await store.EncryptLegacyAsync(BatchSize, stoppingToken);
            if (moved > 0)
                logger.LogInformation("Notification: {Count} push token(s) encrypted.", moved);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // No tumba el servicio: se reintenta en el próximo arranque.
            logger.LogWarning(ex, "Notification: push token encryption pass failed.");
        }
    }
}
