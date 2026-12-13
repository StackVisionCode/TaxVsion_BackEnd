using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxVision.FinancialInsights.Infrastructure.Security;

/// <summary>IA-08: al arrancar, cifra el historial de correcciones que quedó en claro. Una sola pasada.</summary>
public sealed class FinancialMovementChangeEncryptionJob(
    IServiceScopeFactory scopes,
    ILogger<FinancialMovementChangeEncryptionJob> logger
) : BackgroundService
{
    private const int BatchSize = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<FinancialMovementChangeEncryptionStore>();
            var encrypted = await store.EncryptLegacyAsync(BatchSize, ct: stoppingToken);
            if (encrypted > 0)
                logger.LogInformation("FinancialInsights: {Count} correction history row(s) encrypted.", encrypted);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // No tumba el servicio: se reintenta en el próximo arranque.
            logger.LogWarning(ex, "FinancialInsights: correction history encryption pass failed.");
        }
    }
}
