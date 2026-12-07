using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaxVision.Postmaster.Infrastructure.Persistence;

namespace TaxVision.Postmaster.Infrastructure.Feedback.Smtp2Go;

/// <summary>
/// Llave guardada en la BD, en memoria. El job la relee en cada vuelta: un cambio en la consola vale sin reiniciar. Null
/// = rige la de la configuración.
/// </summary>
public sealed class Smtp2GoStoredApiKey(ILogger<Smtp2GoStoredApiKey> logger)
{
    private volatile string? _value;

    public string? Value => _value;

    public async Task RefreshAsync(PostmasterDbContext db, ISecretProtector protector, CancellationToken ct)
    {
        var provider = await db
            .SystemEmailProviders.AsNoTracking()
            .Where(p => p.Enabled && p.ActivityApiKeyCipher != null)
            .OrderBy(p => p.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);
        if (provider is null)
        {
            _value = null;
            return;
        }

        if (protector.TryUnprotect(provider.ActivityApiKeyCipher!.Cipher, out var apiKey, out _))
        {
            _value = apiKey;
            return;
        }

        logger.LogError("The stored SMTP2GO API key can't be decrypted; using the configured one.");
        _value = null;
    }
}
