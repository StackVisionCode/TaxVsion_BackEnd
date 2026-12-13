using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Infrastructure.Persistence;
using TaxVision.Notification.Infrastructure.Persistence.Repositories;
using TaxVision.Notification.Infrastructure.Push;
using Xunit;

namespace TaxVision.Notification.Tests.Integration;

// F3-01 (CA-21): el token push no queda legible en la base; se busca por su huella y el viejo lo cifra el job.
public sealed class PushTokenEncryptionIntegrationTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly ISecretProtector _protector = new PrefixProtector();

    [Fact(Timeout = 120_000)]
    public async Task A_push_token_is_stored_encrypted_and_found_by_its_fingerprint()
    {
        var token = $"fcm:{Guid.NewGuid():N}";
        var id = await RegisterAsync(_tenantId, token);

        var (rawToken, rawHash) = await RawAsync(id);
        Assert.NotEqual(token, rawToken);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))), rawHash);

        await using var db = Context(_tenantId);
        var repository = new PushDeviceTokenRepository(db);
        Assert.Equal(id, (await repository.FindByTokenAsync(_tenantId, token))?.Id);
        Assert.Equal(token, Assert.Single(await repository.ListActiveForUserAsync(_tenantId, _userId)).Token);
    }

    [Fact(Timeout = 120_000)]
    public async Task The_same_token_in_another_office_is_turned_off_by_fingerprint()
    {
        var token = $"fcm:{Guid.NewGuid():N}";
        var otherTenant = Guid.NewGuid();
        await RegisterAsync(otherTenant, token);

        await using var db = Context(_tenantId);
        var turnedOff = await new PushDeviceTokenRepository(db).DeactivateTokenInOtherTenantsAsync(token, _tenantId);

        Assert.Equal(1, turnedOff);
    }

    [Fact(Timeout = 120_000)]
    public async Task The_job_encrypts_a_push_token_left_in_clear()
    {
        var token = $"fcm:{Guid.NewGuid():N}";
        var id = await RegisterAsync(_tenantId, token);
        await ExecuteAsync($"UPDATE dbo.PushDeviceTokens SET Token = '{token}' WHERE Id = '{id}'");

        var moved = await new PushTokenEncryptionStore(Context(_tenantId), _protector).EncryptLegacyAsync(100);

        Assert.True(moved >= 1);
        Assert.NotEqual(token, (await RawAsync(id)).Token);
        await using var db = Context(_tenantId);
        Assert.Equal(
            token,
            Assert.Single(await new PushDeviceTokenRepository(db).ListActiveForUserAsync(_tenantId, _userId)).Token
        );
        Assert.Equal(0, await new PushTokenEncryptionStore(Context(_tenantId), _protector).EncryptLegacyAsync(100));
    }

    [Fact(Timeout = 120_000)]
    public async Task The_migration_formula_gives_the_same_fingerprint_as_the_domain()
    {
        var token = $"apns-{Guid.NewGuid():N}{Guid.NewGuid():N}";
        var id = await RegisterAsync(_tenantId, token);

        await using var connection = new SqlConnection(NotificationIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT CONVERT(nvarchar(64), HASHBYTES('SHA2_256', CAST(LTRIM(RTRIM(@token)) AS varchar(1024))), 2)";
        command.Parameters.AddWithValue("@token", token);
        var sqlHash = (string?)await command.ExecuteScalarAsync();

        Assert.Equal((await RawAsync(id)).Hash, sqlHash);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_cipher_that_does_not_decrypt_fails_instead_of_being_sent_as_a_token()
    {
        var id = await RegisterAsync(_tenantId, $"fcm:{Guid.NewGuid():N}");
        await ExecuteAsync(
            $"UPDATE dbo.PushDeviceTokens SET Token = 'c2VjcmV0LXdpdGgtYW5vdGhlci1rZXktMDEyMzQ1Njc4OQ==' WHERE Id = '{id}'"
        );

        await using var db = Context(_tenantId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PushDeviceTokenRepository(db).ListActiveForUserAsync(_tenantId, _userId)
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task A_legacy_apns_token_in_clear_is_still_read()
    {
        var token =
            Convert.ToHexString(Guid.NewGuid().ToByteArray()) + Convert.ToHexString(Guid.NewGuid().ToByteArray());
        var id = await RegisterAsync(_tenantId, $"fcm:{Guid.NewGuid():N}");
        await ExecuteAsync($"UPDATE dbo.PushDeviceTokens SET Token = '{token}' WHERE Id = '{id}'");

        await using var db = Context(_tenantId);
        Assert.Equal(
            token,
            Assert.Single(await new PushDeviceTokenRepository(db).ListActiveForUserAsync(_tenantId, _userId)).Token
        );
    }

    private async Task<Guid> RegisterAsync(Guid tenantId, string token)
    {
        await using var db = Context(tenantId);
        var device = PushDeviceToken.Register(tenantId, _userId, PushPlatform.Fcm, token, "device-1").Value;
        db.PushDeviceTokens.Add(device);
        await db.SaveChangesAsync();
        return device.Id;
    }

    private static async Task<(string? Token, string? Hash)> RawAsync(Guid id)
    {
        await using var connection = new SqlConnection(NotificationIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Token, TokenHash FROM dbo.PushDeviceTokens WHERE Id = @id";
        command.Parameters.AddWithValue("@id", id);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.GetString(1));
    }

    private static async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(NotificationIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private NotificationDbContext Context(Guid tenantId) =>
        new(
            new DbContextOptionsBuilder<NotificationDbContext>()
                .UseSqlServer(NotificationIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(tenantId),
            _protector
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid value) { }
    }

    // Cifrado de prueba reversible: basta para ver que la columna no guarda el token en claro.
    private sealed class PrefixProtector : ISecretProtector
    {
        private const string Prefix = "encrypted-push-token:";

        public string Protect(string plaintext) => Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));

        public bool TryUnprotect(string? protectedValue, out string plaintext, out SecretUnprotectFailure failure)
        {
            plaintext = string.Empty;
            if (
                string.IsNullOrWhiteSpace(protectedValue)
                || !protectedValue.StartsWith(Prefix, StringComparison.Ordinal)
            )
            {
                failure = SecretUnprotectFailure.MalformedInput;
                return false;
            }
            plaintext = Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue[Prefix.Length..]));
            failure = SecretUnprotectFailure.None;
            return true;
        }
    }
}
