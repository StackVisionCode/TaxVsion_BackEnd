using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxVision.Postmaster.Infrastructure.KeyRotation;

/// <summary>
/// F3-01 (D-69): al arrancar, re-cifra con la clave propia lo que quedó con <c>Encryption:PreviousMasterKey</c>. Sin
/// esa clave no hace nada. Una sola pasada; si falla, se reintenta en el próximo arranque.
/// </summary>
public sealed class SecretReEncryptionJob(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<SecretReEncryptionJob> logger
) : BackgroundService
{
    private const int BatchSize = 500;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(configuration["Encryption:PreviousMasterKey"]))
            return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<SecretReEncryptionStore>();
            var moved = await store.ReEncryptSystemEmailProviderSecretsAsync(BatchSize, stoppingToken);
            logger.LogInformation(
                "Postmaster: re-encrypted {Count} system email provider secret(s) with the current key.",
                moved
            );
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Postmaster: re-encryption with the current key failed.");
        }
    }
}
