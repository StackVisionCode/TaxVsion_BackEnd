using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxVision.Inventory.Infrastructure.Security;

/// <summary>F3-01 (D-70): al arrancar, pasa a la clave actual los Tax ID de proveedores pendientes.</summary>
internal sealed class SupplierTaxIdEncryptionJob(
    IServiceScopeFactory scopes,
    ILogger<SupplierTaxIdEncryptionJob> logger
) : BackgroundService
{
    private const int BatchSize = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<SupplierTaxIdEncryptionStore>();
            var count = await store.EncryptPendingAsync(BatchSize, stoppingToken);
            if (count > 0)
                logger.LogInformation("Inventory: {Count} supplier Tax ID(s) encrypted with the current key.", count);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Inventory: supplier Tax ID encryption failed.");
        }
    }
}
