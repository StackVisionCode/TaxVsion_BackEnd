using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxVision.Signature.Infrastructure.Security;

/// <summary>F3-01 (SP-31): al arrancar, cifra los PTIN/EFIN que quedaron en claro. Una sola pasada.</summary>
public sealed class PreparerIdentifierEncryptionJob(
    IServiceScopeFactory scopes,
    ILogger<PreparerIdentifierEncryptionJob> logger
) : BackgroundService
{
    private const int BatchSize = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<PreparerIdentifierEncryptionStore>();
            var moved = await store.EncryptLegacyAsync(BatchSize, stoppingToken);
            if (moved > 0)
                logger.LogInformation("Signature: {Count} preparer identifier(s) encrypted.", moved);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // No tumba el servicio: se reintenta en el próximo arranque.
            logger.LogWarning(ex, "Signature: preparer identifier encryption pass failed.");
        }
    }
}
