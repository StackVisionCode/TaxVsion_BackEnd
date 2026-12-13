using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Security;

namespace TaxVision.CloudStorage.Tests.Integration;

// F3-01 (D-69): el refresh token cifrado con la clave anterior pasa a la clave propia del servicio.
public sealed class SecretReEncryptionStoreIntegrationTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly byte[] _oldKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _newKey = RandomNumberGenerator.GetBytes(32);

    [Fact(Timeout = 120_000)]
    public async Task Refresh_tokens_under_the_previous_key_are_re_encrypted_with_the_current_key()
    {
        var old = new AesGcmSecretProtector(_oldKey);
        var google = await SeedAsync("google-drive", old.Protect("refresh-google"));
        var onedrive = await SeedAsync("onedrive", old.Protect("refresh-onedrive"));
        var dropbox = await SeedAsync("dropbox", old.Protect("refresh-dropbox"));

        // Lote de 2 sobre 3 filas: recorre más de una página.
        var moved = await Store(new AesGcmSecretProtector(_newKey, _oldKey)).ReEncryptAsync(2, _tenantId);

        Assert.Equal(3, moved);
        var current = new AesGcmSecretProtector(_newKey);
        Assert.Equal("refresh-google", Open(current, await RawAsync(google)));
        Assert.Equal("refresh-onedrive", Open(current, await RawAsync(onedrive)));
        Assert.Equal("refresh-dropbox", Open(current, await RawAsync(dropbox)));
        Assert.Equal(0, await Store(new AesGcmSecretProtector(_newKey, _oldKey)).ReEncryptAsync(2, _tenantId));
    }

    [Fact(Timeout = 120_000)]
    public async Task Without_a_previous_key_nothing_changes()
    {
        var stored = new AesGcmSecretProtector(_oldKey).Protect("refresh-google");
        var id = await SeedAsync("google-drive", stored);

        var moved = await Store(new AesGcmSecretProtector(_newKey)).ReEncryptAsync(100, _tenantId);

        Assert.Equal(0, moved);
        Assert.Equal(stored, await RawAsync(id));
    }

    [Fact(Timeout = 120_000)]
    public async Task A_token_already_under_the_current_key_is_left_as_is()
    {
        var stored = new AesGcmSecretProtector(_newKey).Protect("refresh-google");
        var id = await SeedAsync("google-drive", stored);

        var moved = await Store(new AesGcmSecretProtector(_newKey, _oldKey)).ReEncryptAsync(100, _tenantId);

        Assert.Equal(0, moved);
        Assert.Equal(stored, await RawAsync(id));
    }

    private static string Open(AesGcmSecretProtector protector, string? stored)
    {
        Assert.True(protector.TryUnprotect(stored, out var plain, out _));
        return plain;
    }

    private SecretReEncryptionStore Store(AesGcmSecretProtector protector) => new(Context(), protector);

    private async Task<Guid> SeedAsync(string provider, string protectedRefreshToken)
    {
        await using var db = Context();
        var connection = TenantCloudConnection.Connect(_tenantId, provider, "owner@example.com", protectedRefreshToken);
        db.CloudConnections.Add(connection);
        await db.SaveChangesAsync();
        return connection.Id;
    }

    private static async Task<string?> RawAsync(Guid id)
    {
        await using var connection = new SqlConnection(CloudStorageIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ProtectedRefreshToken FROM dbo.TenantCloudConnections WHERE Id = @id";
        command.Parameters.AddWithValue("@id", id);
        return await command.ExecuteScalarAsync() as string;
    }

    private CloudStorageDbContext Context() =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer(CloudStorageIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(_tenantId)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid value) { }
    }
}
