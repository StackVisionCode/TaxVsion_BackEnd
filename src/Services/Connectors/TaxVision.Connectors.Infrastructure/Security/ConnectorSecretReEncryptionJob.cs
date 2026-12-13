using BuildingBlocks.Infrastructure.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxVision.Connectors.Infrastructure.Security;

/// <summary>D-69: al arrancar, pasa a la clave actual las contraseñas IMAP/SMTP y los tokens OAuth cifrados con la anterior. Nunca tumba el servicio.</summary>
public sealed class ConnectorSecretReEncryptionJob(
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    ILogger<ConnectorSecretReEncryptionJob> logger
) : BackgroundService
{
    private const int BatchSize = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await lifetime.WaitForApplicationStartedAsync(stoppingToken);
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<ConnectorSecretReEncryptionStore>();
            var result = await store.ReEncryptAsync(BatchSize, ct: stoppingToken);
            logger.LogInformation(
                "Connectors mailbox secrets: {Count} value(s) re-encrypted to key version {Version}.",
                result.ReEncrypted,
                result.CurrentKeyVersion
            );
            if (result.Unreadable > 0)
                logger.LogWarning(
                    "Connectors mailbox secrets: {Count} value(s) use a key version that is not configured.",
                    result.Unreadable
                );
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Apagado: lo guardado queda; el resto sigue en el próximo arranque.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Connectors mailbox secrets re-encryption failed; it will retry on the next start.");
        }
    }
}
