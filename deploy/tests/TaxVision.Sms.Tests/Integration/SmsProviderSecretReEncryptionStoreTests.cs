using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Sms.Infrastructure.Persistence;
using TaxVision.Sms.Infrastructure.Providers.Platform;

namespace TaxVision.Sms.Tests.Integration;

/// <summary>
/// D-69: las credenciales de proveedores de SMS guardadas con la clave anterior (valor y valor anterior) pasan a la
/// actual y la clave nueva sola las lee. Base temporal; el pase se limita a la cuenta de la prueba.
/// </summary>
public sealed class SmsProviderSecretReEncryptionStoreTests : IAsyncLifetime
{
    private const string PublicUrl = "https://sms.example.com/send";
    private readonly string _oldKey = NewKey();
    private readonly string _newKey = NewKey();
    private readonly Guid _accountId = Guid.NewGuid();
    private readonly Guid _otherAccountId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        var old = new SmsProviderSecretCipher(Options(_oldKey, 1));
        await SeedAccountAsync(_accountId, old.Protect("cred-current"), old.Protect("cred-previous"));
        await SeedAccountAsync(_otherAccountId, old.Protect("other-cred"), null);
    }

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(SmsIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM SmsProviderAccountFields WHERE AccountId IN (@a, @b); "
            + "DELETE FROM SmsProviderAccounts WHERE Id IN (@a, @b);";
        command.Parameters.AddWithValue("@a", _accountId);
        command.Parameters.AddWithValue("@b", _otherAccountId);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Secrets_under_the_previous_key_are_re_encrypted_and_the_new_key_alone_reads_them()
    {
        var options = Options(_newKey, 2, _oldKey, 1);
        await using (var db = NewContext())
        {
            var store = new SmsProviderSecretReEncryptionStore(db, new SmsProviderSecretCipher(options), options);
            var first = await store.ReEncryptAsync(batchSize: 1, onlyAccountId: _accountId);
            var second = await store.ReEncryptAsync(batchSize: 1, onlyAccountId: _accountId);

            // El valor y el valor anterior de la credencial; la URL no es secreta.
            Assert.Equal(2, first.ReEncrypted);
            Assert.Equal(0, second.ReEncrypted);
        }

        var newKeyOnly = new SmsProviderSecretCipher(Options(_newKey, 2));
        var fields = await ReadFieldsAsync(_accountId);
        var credential = fields.Single(f => f.Name == "credential");
        Assert.StartsWith("v2.", credential.Value);
        Assert.True(newKeyOnly.TryUnprotect(credential.Value, out var current));
        Assert.Equal("cred-current", current);
        Assert.True(newKeyOnly.TryUnprotect(credential.PreviousValue!, out var previous));
        Assert.Equal("cred-previous", previous);
        Assert.Equal(PublicUrl, fields.Single(f => f.Name == "baseUrl").Value);

        // Fuera del alcance de la prueba no se toca nada.
        var other = await ReadFieldsAsync(_otherAccountId);
        Assert.StartsWith("v1.", other.Single(f => f.Name == "credential").Value);
    }

    [Fact]
    public async Task Without_a_previous_key_nothing_is_re_encrypted()
    {
        var options = Options(_newKey, 2);
        await using var db = NewContext();
        var result = await new SmsProviderSecretReEncryptionStore(
            db,
            new SmsProviderSecretCipher(options),
            options
        ).ReEncryptAsync(batchSize: 10, onlyAccountId: _accountId);

        Assert.Equal(0, result.ReEncrypted);
        var fields = await ReadFieldsAsync(_accountId);
        Assert.StartsWith("v1.", fields.Single(f => f.Name == "credential").Value);
    }

    private static async Task SeedAccountAsync(Guid accountId, string credential, string? previousCredential)
    {
        await using var connection = new SqlConnection(SmsIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO SmsProviderAccounts (Id, Code, CredentialsVersion, UpdatedAtUtc) "
            + "VALUES (@id, @code, 1, SYSUTCDATETIME()); "
            + "INSERT INTO SmsProviderAccountFields (AccountId, Name, IsSecret, Value, Hint, PreviousValue) VALUES "
            + "(@id, 'credential', 1, @credential, 'cred', @previous), (@id, 'baseUrl', 0, @url, NULL, NULL);";
        command.Parameters.AddWithValue("@id", accountId);
        command.Parameters.AddWithValue("@code", $"t{accountId:N}"[..20]);
        command.Parameters.AddWithValue("@credential", credential);
        command.Parameters.AddWithValue("@previous", (object?)previousCredential ?? DBNull.Value);
        command.Parameters.AddWithValue("@url", PublicUrl);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<(string Name, string Value, string? PreviousValue)>> ReadFieldsAsync(Guid accountId)
    {
        await using var connection = new SqlConnection(SmsIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name, Value, PreviousValue FROM SmsProviderAccountFields WHERE AccountId = @id";
        command.Parameters.AddWithValue("@id", accountId);
        var rows = new List<(string, string, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        return rows;
    }

    private static SmsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<SmsDbContext>().UseSqlServer(SmsIntegrationDatabase.ConnectionString).Options,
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
