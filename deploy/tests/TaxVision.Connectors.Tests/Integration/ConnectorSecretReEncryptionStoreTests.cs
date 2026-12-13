using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Persistence;
using TaxVision.Connectors.Infrastructure.Security;

namespace TaxVision.Connectors.Tests.Integration;

/// <summary>
/// D-69: contraseñas IMAP/SMTP y tokens OAuth guardados con la clave anterior pasan a la actual y la clave nueva sola
/// los lee. Base temporal; el pase se limita al buzón de la prueba.
/// </summary>
public sealed class ConnectorSecretReEncryptionStoreTests : IAsyncLifetime
{
    private readonly string _oldKey = NewKey();
    private readonly string _newKey = NewKey();
    private readonly Guid _accountId = Guid.NewGuid();
    private readonly Guid _otherAccountId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        var old = Protector(Options(_oldKey, 1));
        var now = DateTime.UtcNow;
        await using var db = NewContext();
        foreach (var accountId in new[] { _accountId, _otherAccountId })
        {
            db.ImapCredentials.Add(
                ImapCredentials.Create(accountId, "imap.example.com", 993, true, "user", old.Protect("imap-pass")).Value
            );
            db.SmtpCredentials.Add(
                SmtpCredentials.Create(accountId, "smtp.example.com", 587, true, "user", old.Protect("smtp-pass")).Value
            );
            var connection = OAuthConnection.Create(accountId, ProviderCode.Graph, "client", "scope", now).Value;
            connection.AttachToken(
                OAuthToken.Create(connection.Id, old.Protect("access"), old.Protect("refresh"), now, now).Value
            );
            db.OAuthConnections.Add(connection);
        }
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        var accounts = new[] { _accountId, _otherAccountId };
        await using var db = NewContext();
        await db.ImapCredentials.Where(c => accounts.Contains(c.AccountId)).ExecuteDeleteAsync();
        await db.SmtpCredentials.Where(c => accounts.Contains(c.AccountId)).ExecuteDeleteAsync();
        var connections = db.OAuthConnections.Where(c => accounts.Contains(c.AccountId)).Select(c => c.Id);
        await db.OAuthTokens.Where(t => connections.Contains(t.ConnectionId)).ExecuteDeleteAsync();
        await db.OAuthConnections.Where(c => accounts.Contains(c.AccountId)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Secrets_under_the_previous_key_are_re_encrypted_and_the_new_key_alone_reads_them()
    {
        var options = Options(_newKey, 2, _oldKey, 1);
        await using (var db = NewContext())
        {
            var store = new ConnectorSecretReEncryptionStore(db, Protector(options), options);
            var first = await store.ReEncryptAsync(batchSize: 1, onlyAccountId: _accountId);
            var second = await store.ReEncryptAsync(batchSize: 1, onlyAccountId: _accountId);

            // Una contraseña IMAP, una SMTP y el par de tokens OAuth.
            Assert.Equal(4, first.ReEncrypted);
            Assert.Equal(0, second.ReEncrypted);
        }

        var newKeyOnly = Protector(Options(_newKey, 2));
        await using var check = NewContext();
        var imap = await check.ImapCredentials.AsNoTracking().SingleAsync(c => c.AccountId == _accountId);
        var smtp = await check.SmtpCredentials.AsNoTracking().SingleAsync(c => c.AccountId == _accountId);
        var token = await check
            .OAuthConnections.AsNoTracking()
            .Where(c => c.AccountId == _accountId)
            .Join(check.OAuthTokens, c => c.Id, t => t.ConnectionId, (_, t) => t)
            .SingleAsync();
        Assert.Equal("imap-pass", newKeyOnly.Unprotect(imap.PasswordCipher));
        Assert.Equal("smtp-pass", newKeyOnly.Unprotect(smtp.PasswordCipher));
        Assert.Equal("access", newKeyOnly.Unprotect(token.AccessTokenCipher));
        Assert.Equal("refresh", newKeyOnly.Unprotect(token.RefreshTokenCipher));
        Assert.All(
            new[] { imap.PasswordCipher, smtp.PasswordCipher, token.AccessTokenCipher, token.RefreshTokenCipher },
            secret => Assert.Equal(2, secret.KeyVersion)
        );

        // Fuera del alcance de la prueba no se toca nada.
        var other = await check.ImapCredentials.AsNoTracking().SingleAsync(c => c.AccountId == _otherAccountId);
        Assert.Equal(1, other.PasswordCipher.KeyVersion);
    }

    [Fact]
    public async Task Without_a_previous_key_nothing_is_re_encrypted()
    {
        var options = Options(_newKey, 2);
        await using var db = NewContext();
        var result = await new ConnectorSecretReEncryptionStore(db, Protector(options), options).ReEncryptAsync(
            batchSize: 10,
            onlyAccountId: _accountId
        );

        Assert.Equal(0, result.ReEncrypted);
        await using var check = NewContext();
        var imap = await check.ImapCredentials.AsNoTracking().SingleAsync(c => c.AccountId == _accountId);
        Assert.Equal(1, imap.PasswordCipher.KeyVersion);
    }

    private static EncryptedSecretProtector Protector(IOptions<RotatingSecretProtectionOptions> options) =>
        new(new AesGcmRotatingSecretProtector(options));

    private static ConnectorsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<ConnectorsDbContext>()
                .UseSqlServer(ConnectorsIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private static IOptions<RotatingSecretProtectionOptions> Options(
        string key,
        short version,
        string? previousKey = null,
        short? previousVersion = null
    ) =>
        Microsoft.Extensions.Options.Options.Create(
            new RotatingSecretProtectionOptions
            {
                MasterKey = key,
                MasterKeyVersion = version,
                PreviousMasterKey = previousKey,
                PreviousMasterKeyVersion = previousVersion,
            }
        );

    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
