using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Domain.Providers;
using TaxVision.Postmaster.Infrastructure.KeyRotation;

namespace TaxVision.Postmaster.Tests.Integration;

// F3-01 (D-69): la contraseña SMTP y la llave de SMTP2GO cifradas con la clave anterior pasan a la clave propia de
// Postmaster; una segunda pasada no cambia nada y sin clave anterior no se toca nada.
[Collection(PostmasterTemporaryDatabase.Collection)]
public sealed class SecretReEncryptionStoreTests : IAsyncLifetime
{
    private const int BatchSize = 1;
    private readonly PostmasterTemporaryDatabase _database = new("pmsrekey");
    private readonly AesGcmSecretProtector _oldKey;
    private readonly AesGcmSecretProtector _newKey;
    private readonly AesGcmSecretProtector _rotating;

    public SecretReEncryptionStoreTests()
    {
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var newKey = RandomNumberGenerator.GetBytes(32);
        _oldKey = new AesGcmSecretProtector(oldKey);
        _newKey = new AesGcmSecretProtector(newKey);
        _rotating = new AesGcmSecretProtector(newKey, oldKey);
    }

    public Task InitializeAsync() => _database.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task Provider_secrets_under_the_previous_key_are_re_encrypted_with_the_current_one()
    {
        var old = await SeedAsync("old-smtp", _oldKey.Protect("smtp-password"), _oldKey.Protect("api-key-old"));
        var currentPassword = _newKey.Protect("already-current");
        var current = await SeedAsync("current-smtp", currentPassword, null);
        var empty = await SeedAsync("no-password", null, null);

        long moved;
        await using (var db = _database.NewContext())
            moved = await new SecretReEncryptionStore(db, _rotating).ReEncryptSystemEmailProviderSecretsAsync(
                BatchSize
            );

        Assert.Equal(2, moved);
        var providers = await ProvidersAsync();
        Assert.True(_newKey.TryUnprotect(providers[old].PasswordCipher!.Cipher, out var password, out _));
        Assert.Equal("smtp-password", password);
        Assert.True(_newKey.TryUnprotect(providers[old].ActivityApiKeyCipher!.Cipher, out var apiKey, out _));
        Assert.Equal("api-key-old", apiKey);
        Assert.Equal(currentPassword, providers[current].PasswordCipher!.Cipher);
        Assert.Null(providers[current].ActivityApiKeyCipher);
        Assert.Null(providers[empty].PasswordCipher);

        await using (var db = _database.NewContext())
            Assert.Equal(
                0,
                await new SecretReEncryptionStore(db, _rotating).ReEncryptSystemEmailProviderSecretsAsync(BatchSize)
            );
    }

    [Fact(Timeout = 120_000)]
    public async Task Without_a_previous_key_nothing_changes()
    {
        var cipher = _oldKey.Protect("smtp-password");
        var id = await SeedAsync("old-smtp", cipher, null);

        await using (var db = _database.NewContext())
            Assert.Equal(
                0,
                await new SecretReEncryptionStore(db, _newKey).ReEncryptSystemEmailProviderSecretsAsync(BatchSize)
            );

        Assert.Equal(cipher, (await ProvidersAsync())[id].PasswordCipher!.Cipher);
    }

    private async Task<Guid> SeedAsync(string code, string? passwordCipher, string? apiKeyCipher)
    {
        var provider = SystemEmailProvider
            .Create(
                code,
                code,
                EmailProviderType.Smtp,
                "no-reply@example.test",
                null,
                "smtp.example.test",
                587,
                true,
                passwordCipher is null ? null : "user",
                passwordCipher,
                60,
                DateTime.UtcNow
            )
            .Value;
        if (apiKeyCipher is not null)
            provider.SetActivityApiKey(apiKeyCipher, "-old", DateTime.UtcNow);
        await using var db = _database.NewContext();
        db.SystemEmailProviders.Add(provider);
        await db.SaveChangesAsync();
        return provider.Id;
    }

    private async Task<Dictionary<Guid, SystemEmailProvider>> ProvidersAsync()
    {
        await using var db = _database.NewContext();
        return await db.SystemEmailProviders.AsNoTracking().ToDictionaryAsync(p => p.Id);
    }
}
