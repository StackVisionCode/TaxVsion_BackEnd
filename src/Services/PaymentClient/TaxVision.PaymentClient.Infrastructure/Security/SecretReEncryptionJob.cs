using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxVision.PaymentClient.Infrastructure.Security;

/// <summary>
/// F3-01 (D-69): al arrancar, re-cifra con la clave propia del servicio lo que quedó con
/// <c>Encryption:PreviousMasterKey</c>. Sin esa clave no hace nada. Una sola pasada; la segunda no cambia nada.
/// </summary>
public sealed class SecretReEncryptionJob(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<SecretReEncryptionJob> logger
) : BackgroundService
{
    private const int BatchSize = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(configuration["Encryption:PreviousMasterKey"]))
            return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<SecretReEncryptionStore>();
            var moved = await store.ReEncryptAsync(BatchSize, ct: stoppingToken);
            logger.LogInformation("PaymentClient: {Count} secret(s) re-encrypted with the current key.", moved);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // No tumba el servicio: se reintenta en el próximo arranque.
            logger.LogError(ex, "PaymentClient: secret re-encryption pass failed.");
        }
    }
}
