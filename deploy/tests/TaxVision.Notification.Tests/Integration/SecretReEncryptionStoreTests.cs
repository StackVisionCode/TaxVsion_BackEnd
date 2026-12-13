using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Infrastructure.KeyRotation;
using TaxVision.Notification.Infrastructure.Persistence;
using TaxVision.Notification.Infrastructure.Persistence.Repositories;
using Xunit;

namespace TaxVision.Notification.Tests.Integration;

// F3-01 (D-69): lo cifrado con la clave anterior pasa a la clave propia del servicio; una segunda pasada no cambia
// nada. Claves al azar por prueba: solo las filas de la prueba abren con la clave "anterior".
public sealed class SecretReEncryptionStoreTests
{
    private const int BatchSize = 3;
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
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

    [Fact(Timeout = 120_000)]
    public async Task A_push_token_under_the_previous_key_is_re_encrypted_with_the_current_one()
    {
        var token = $"fcm:{Guid.NewGuid():N}";
        var id = await RegisterPushTokenAsync(token);

        Assert.Equal(1, await Store(_rotating).ReEncryptPushTokensAsync(BatchSize));

        Assert.True(_newKey.TryUnprotect(await RawAsync("dbo.PushDeviceTokens", "Token", id), out var plain, out _));
        Assert.Equal(token, plain);
        await using (var db = Context(_tenantId, _newKey))
            Assert.Equal(
                token,
                Assert.Single(await new PushDeviceTokenRepository(db).ListActiveForUserAsync(_tenantId, _userId)).Token
            );
        Assert.Equal(0, await Store(_rotating).ReEncryptPushTokensAsync(BatchSize));
    }

    [Fact(Timeout = 120_000)]
    public async Task Email_account_secrets_under_the_previous_key_are_re_encrypted_and_the_rest_is_left_alone()
    {
        var accountId = Guid.NewGuid();
        var newSecret = _newKey.Protect("already-current");
        await ExecuteAsync(
            """
            INSERT INTO dbo.PlatformEmailAccounts (Id, Code, Version, UpdatedAtUtc) VALUES (@account, @code, 1, SYSUTCDATETIME());
            INSERT INTO dbo.PlatformEmailAccountFields (AccountId, Name, IsSecret, Value, Hint, PreviousValue)
            VALUES (@account, 'password', 1, @oldValue, 'pass', @oldPrevious),
                   (@account, 'apiKey', 1, @newValue, 'rent', NULL),
                   (@account, 'fromAddress', 0, 'ops@example.test', NULL, NULL);
            """,
            ("@account", accountId),
            ("@code", $"t-{accountId:N}"[..30]),
            ("@oldValue", _oldKey.Protect("smtp-password")),
            ("@oldPrevious", _oldKey.Protect("previous-password")),
            ("@newValue", newSecret)
        );
        try
        {
            Assert.Equal(2, await Store(_rotating).ReEncryptEmailAccountSecretsAsync(BatchSize));

            var fields = await FieldsAsync(accountId);
            Assert.True(_newKey.TryUnprotect(fields["password"].Value, out var value, out _));
            Assert.Equal("smtp-password", value);
            Assert.True(_newKey.TryUnprotect(fields["password"].Previous, out var previous, out _));
            Assert.Equal("previous-password", previous);
            Assert.Equal(newSecret, fields["apiKey"].Value);
            Assert.Null(fields["apiKey"].Previous);
            Assert.Equal("ops@example.test", fields["fromAddress"].Value);
            Assert.Equal(0, await Store(_rotating).ReEncryptEmailAccountSecretsAsync(BatchSize));
        }
        finally
        {
            await ExecuteAsync(
                "DELETE FROM dbo.PlatformEmailAccountFields WHERE AccountId = @account; DELETE FROM dbo.PlatformEmailAccounts WHERE Id = @account;",
                ("@account", accountId)
            );
        }
    }

    [Fact(Timeout = 120_000)]
    public async Task The_apple_key_under_the_previous_key_is_re_encrypted_with_the_current_one()
    {
        var id = Guid.NewGuid();
        await InsertAppleKeyAsync(id, _oldKey.Protect("-----BEGIN PRIVATE KEY-----test"));
        try
        {
            Assert.Equal(1, await Store(_rotating).ReEncryptAppleCallPushKeysAsync(BatchSize));

            Assert.True(
                _newKey.TryUnprotect(
                    await RawAsync("dbo.AppleCallPushAccounts", "ProtectedKey", id),
                    out var key,
                    out _
                )
            );
            Assert.Equal("-----BEGIN PRIVATE KEY-----test", key);
            Assert.Equal(0, await Store(_rotating).ReEncryptAppleCallPushKeysAsync(BatchSize));
        }
        finally
        {
            await ExecuteAsync("DELETE FROM dbo.AppleCallPushAccounts WHERE Id = @id", ("@id", id));
        }
    }

    [Fact(Timeout = 120_000)]
    public async Task Without_a_previous_key_nothing_changes()
    {
        var pushId = await RegisterPushTokenAsync($"fcm:{Guid.NewGuid():N}");
        var appleId = Guid.NewGuid();
        await InsertAppleKeyAsync(appleId, _oldKey.Protect("-----BEGIN PRIVATE KEY-----test"));
        try
        {
            var before = await RawAsync("dbo.PushDeviceTokens", "Token", pushId);
            var store = Store(_newKey);

            Assert.Equal(0, await store.ReEncryptPushTokensAsync(BatchSize));
            Assert.Equal(0, await store.ReEncryptEmailAccountSecretsAsync(BatchSize));
            Assert.Equal(0, await store.ReEncryptAppleCallPushKeysAsync(BatchSize));
            Assert.Equal(before, await RawAsync("dbo.PushDeviceTokens", "Token", pushId));
            Assert.True(
                _oldKey.TryUnprotect(await RawAsync("dbo.AppleCallPushAccounts", "ProtectedKey", appleId), out _, out _)
            );
        }
        finally
        {
            await ExecuteAsync("DELETE FROM dbo.AppleCallPushAccounts WHERE Id = @id", ("@id", appleId));
        }
    }

    private SecretReEncryptionStore Store(ISecretReProtector reProtector) =>
        new(Context(Guid.Empty, null), reProtector);

    // El contexto con la clave anterior guarda el token como quedó antes del cambio de clave.
    private async Task<Guid> RegisterPushTokenAsync(string token)
    {
        await using var db = Context(_tenantId, _oldKey);
        var device = PushDeviceToken.Register(_tenantId, _userId, PushPlatform.Fcm, token, "device-1").Value;
        db.PushDeviceTokens.Add(device);
        await db.SaveChangesAsync();
        return device.Id;
    }

    private static Task InsertAppleKeyAsync(Guid id, string protectedKey) =>
        ExecuteAsync(
            """
            INSERT INTO dbo.AppleCallPushAccounts
                (Id, Enabled, KeyId, TeamId, BundleId, UseSandbox, ProtectedKey, Version, UpdatedAtUtc, UpdatedByUserId)
            VALUES (@id, 0, 'ABCDE12345', 'TEAM123456', 'com.example.test', 0, @key, 1, SYSUTCDATETIME(), @id)
            """,
            ("@id", id),
            ("@key", protectedKey)
        );

    private static async Task<Dictionary<string, (string Value, string? Previous)>> FieldsAsync(Guid accountId)
    {
        await using var connection = new SqlConnection(NotificationIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT Name, Value, PreviousValue FROM dbo.PlatformEmailAccountFields WHERE AccountId = @account";
        command.Parameters.AddWithValue("@account", accountId);
        await using var reader = await command.ExecuteReaderAsync();
        var fields = new Dictionary<string, (string, string?)>();
        while (await reader.ReadAsync())
            fields[reader.GetString(0)] = (reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
        return fields;
    }

    private static async Task<string> RawAsync(string table, string column, Guid id)
    {
        await using var connection = new SqlConnection(NotificationIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {column} FROM {table} WHERE Id = @id";
        command.Parameters.AddWithValue("@id", id);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(NotificationIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private static NotificationDbContext Context(Guid tenantId, ISecretProtector? protector) =>
        new(
            new DbContextOptionsBuilder<NotificationDbContext>()
                .UseSqlServer(NotificationIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(tenantId),
            protector
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => tenantId != Guid.Empty;

        public void SetTenant(Guid value) { }
    }
}
