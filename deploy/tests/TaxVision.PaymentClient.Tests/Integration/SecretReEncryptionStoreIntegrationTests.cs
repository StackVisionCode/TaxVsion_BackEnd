using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Data.SqlClient;
using TaxVision.PaymentClient.Domain.TenantPaymentConfigs;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Infrastructure.Security;
using Xunit;

namespace TaxVision.PaymentClient.Tests.Integration;

// F3-01 (D-69): las claves del proveedor y los secretos de webhook cifrados con la clave anterior pasan a la propia.
public sealed class SecretReEncryptionStoreIntegrationTests
{
    private static readonly DateTime NowUtc = DateTime.UtcNow;
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly byte[] _oldKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _newKey = RandomNumberGenerator.GetBytes(32);

    [Fact(Timeout = 120_000)]
    public async Task Provider_and_webhook_secrets_under_the_previous_key_are_re_encrypted_with_the_current_key()
    {
        var (configId, endpointId) = await SeedAsync(new AesGcmSecretProtector(_oldKey));

        // Lote de 1: cada columna recorre más de una página si hubiera más filas.
        var moved = await Store(new AesGcmSecretProtector(_newKey, _oldKey)).ReEncryptAsync(1, _tenantId);

        Assert.Equal(3, moved);
        var current = new AesGcmSecretProtector(_newKey);
        Assert.Equal(
            "sk_test_office",
            Open(current, await RawAsync("TenantPaymentConfigs", "SecretKeyEncrypted", configId))
        );
        Assert.Equal(
            "whsec_config",
            Open(current, await RawAsync("TenantPaymentConfigs", "WebhookSecretEncrypted", configId))
        );
        Assert.Equal(
            "whsec_endpoint",
            Open(current, await RawAsync("TenantWebhookEndpoints", "SigningSecretEncrypted", endpointId))
        );
        Assert.Equal(0, await Store(new AesGcmSecretProtector(_newKey, _oldKey)).ReEncryptAsync(1, _tenantId));
    }

    [Fact(Timeout = 120_000)]
    public async Task Without_a_previous_key_nothing_changes()
    {
        var (configId, endpointId) = await SeedAsync(new AesGcmSecretProtector(_oldKey));
        var secretKey = await RawAsync("TenantPaymentConfigs", "SecretKeyEncrypted", configId);
        var signingSecret = await RawAsync("TenantWebhookEndpoints", "SigningSecretEncrypted", endpointId);

        var moved = await Store(new AesGcmSecretProtector(_newKey)).ReEncryptAsync(100, _tenantId);

        Assert.Equal(0, moved);
        Assert.Equal(secretKey, await RawAsync("TenantPaymentConfigs", "SecretKeyEncrypted", configId));
        Assert.Equal(signingSecret, await RawAsync("TenantWebhookEndpoints", "SigningSecretEncrypted", endpointId));
    }

    private static string Open(AesGcmSecretProtector protector, string? stored)
    {
        Assert.True(protector.TryUnprotect(stored, out var plain, out _));
        return plain;
    }

    private SecretReEncryptionStore Store(AesGcmSecretProtector protector) =>
        new(PaymentClientTestDatabase.NewContext(_tenantId), protector);

    private async Task<(Guid ConfigId, Guid EndpointId)> SeedAsync(AesGcmSecretProtector protector)
    {
        await using var db = PaymentClientTestDatabase.NewContext(_tenantId);
        var config = TenantPaymentConfig
            .Create(
                _tenantId,
                PaymentProviderCode.Stripe,
                TenantPaymentMode.DirectApiKeys,
                "pk_test_office",
                StatementDescriptor.Create("ACME TAX SVC").Value,
                NowUtc
            )
            .Value;
        Assert.True(
            config
                .UpdateSecrets(
                    EncryptedSecret.Create(protector.Protect("sk_test_office")).Value,
                    EncryptedSecret.Create(protector.Protect("whsec_config")).Value,
                    Guid.Empty,
                    NowUtc
                )
                .IsSuccess
        );
        var endpointId = config
            .AddWebhookEndpoint(
                "https://example.com/webhooks/stripe",
                EncryptedSecret.Create(protector.Protect("whsec_endpoint")).Value,
                NowUtc
            )
            .Value;
        db.TenantPaymentConfigs.Add(config);
        await db.SaveChangesAsync();
        return (config.Id, endpointId);
    }

    private static async Task<string?> RawAsync(string table, string column, Guid id)
    {
        await using var connection = new SqlConnection(PaymentClientTestDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {column} FROM dbo.{table} WHERE Id = @id";
        command.Parameters.AddWithValue("@id", id);
        return await command.ExecuteScalarAsync() as string;
    }
}
