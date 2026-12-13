using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.PaymentApp.Infrastructure.Persistence;
using TaxVision.PaymentApp.Infrastructure.Providers.Platform;

namespace TaxVision.PaymentApp.Tests.Integration;

/// <summary>
/// D-69: las credenciales de los proveedores de cobro guardadas con la clave anterior (valor y valor anterior) pasan a la
/// actual y la clave nueva sola las lee. Base temporal; el pase se limita al proveedor de la prueba.
/// </summary>
public sealed class PlatformProviderSecretReEncryptionStoreTests : IAsyncLifetime
{
    private const string PublicUrl = "https://pay.example.com/api";
    private readonly string _oldKey = NewKey();
    private readonly string _newKey = NewKey();
    private readonly Guid _providerId = Guid.NewGuid();
    private readonly Guid _otherProviderId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        var old = new PlatformProviderSecretCipher(Options(_oldKey, 1));
        await SeedProviderAsync(_providerId, "Paddle", old.Protect("cred-current"), old.Protect("cred-previous"));
        await SeedProviderAsync(_otherProviderId, "Square", old.Protect("other-cred"), null);
    }

    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(PaymentAppWolverineHost.Connection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM PlatformPaymentProviderFields WHERE ProviderId IN (@a, @b); "
            + "DELETE FROM PlatformPaymentProviders WHERE Id IN (@a, @b);";
        command.Parameters.AddWithValue("@a", _providerId);
        command.Parameters.AddWithValue("@b", _otherProviderId);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Secrets_under_the_previous_key_are_re_encrypted_and_the_new_key_alone_reads_them()
    {
        var options = Options(_newKey, 2, _oldKey, 1);
        await using (var db = NewContext())
        {
            var store = new PlatformProviderSecretReEncryptionStore(
                db,
                new PlatformProviderSecretCipher(options),
                options
            );
            var first = await store.ReEncryptAsync(batchSize: 1, onlyProviderId: _providerId);
            var second = await store.ReEncryptAsync(batchSize: 1, onlyProviderId: _providerId);

            // El valor y el valor anterior de la clave; la URL no es secreta.
            Assert.Equal(2, first.ReEncrypted);
            Assert.Equal(0, second.ReEncrypted);
        }

        var newKeyOnly = new PlatformProviderSecretCipher(Options(_newKey, 2));
        var fields = await ReadFieldsAsync(_providerId);
        var credential = fields.Single(f => f.Name == "apiKey");
        Assert.StartsWith("v2.", credential.Value);
        Assert.True(newKeyOnly.TryUnprotect(credential.Value, out var current));
        Assert.Equal("cred-current", current);
        Assert.True(newKeyOnly.TryUnprotect(credential.PreviousValue!, out var previous));
        Assert.Equal("cred-previous", previous);
        Assert.Equal(PublicUrl, fields.Single(f => f.Name == "baseUrl").Value);

        // Fuera del alcance de la prueba no se toca nada.
        var other = await ReadFieldsAsync(_otherProviderId);
        Assert.StartsWith("v1.", other.Single(f => f.Name == "apiKey").Value);
    }

    [Fact]
    public async Task Without_a_previous_key_nothing_is_re_encrypted()
    {
        var options = Options(_newKey, 2);
        await using var db = NewContext();
        var result = await new PlatformProviderSecretReEncryptionStore(
            db,
            new PlatformProviderSecretCipher(options),
            options
        ).ReEncryptAsync(batchSize: 10, onlyProviderId: _providerId);

        Assert.Equal(0, result.ReEncrypted);
        var fields = await ReadFieldsAsync(_providerId);
        Assert.StartsWith("v1.", fields.Single(f => f.Name == "apiKey").Value);
    }

    private static async Task SeedProviderAsync(
        Guid providerId,
        string code,
        string credential,
        string? previousCredential
    )
    {
        await using var connection = new SqlConnection(PaymentAppWolverineHost.Connection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO PlatformPaymentProviders (Id, Code, Mode, CredentialsVersion, UpdatedAtUtc) "
            + "VALUES (@id, @code, 'Test', 1, SYSUTCDATETIME()); "
            + "INSERT INTO PlatformPaymentProviderFields (ProviderId, Name, IsSecret, Value, Hint, PreviousValue) VALUES "
            + "(@id, 'apiKey', 1, @credential, '5678', @previous), (@id, 'baseUrl', 0, @url, NULL, NULL);";
        command.Parameters.AddWithValue("@id", providerId);
        command.Parameters.AddWithValue("@code", code);
        command.Parameters.AddWithValue("@credential", credential);
        command.Parameters.AddWithValue("@previous", (object?)previousCredential ?? DBNull.Value);
        command.Parameters.AddWithValue("@url", PublicUrl);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<(string Name, string Value, string? PreviousValue)>> ReadFieldsAsync(Guid providerId)
    {
        await using var connection = new SqlConnection(PaymentAppWolverineHost.Connection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT Name, Value, PreviousValue FROM PlatformPaymentProviderFields WHERE ProviderId = @id";
        command.Parameters.AddWithValue("@id", providerId);
        var rows = new List<(string, string, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        return rows;
    }

    private static PaymentAppDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<PaymentAppDbContext>().UseSqlServer(PaymentAppWolverineHost.Connection).Options,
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
