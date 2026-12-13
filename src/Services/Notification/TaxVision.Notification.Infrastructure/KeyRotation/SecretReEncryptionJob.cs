using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TaxVision.Notification.Infrastructure.KeyRotation;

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
            var pushTokens = await store.ReEncryptPushTokensAsync(BatchSize, stoppingToken);
            var emailSecrets = await store.ReEncryptEmailAccountSecretsAsync(BatchSize, stoppingToken);
            var appleKeys = await store.ReEncryptAppleCallPushKeysAsync(BatchSize, stoppingToken);
            logger.LogInformation(
                "Notification: re-encrypted with the current key {PushTokens} push token(s), {EmailSecrets} email account secret(s) and {AppleKeys} Apple key(s).",
                pushTokens,
                emailSecrets,
                appleKeys
            );
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Notification: re-encryption with the current key failed.");
        }
    }
}
