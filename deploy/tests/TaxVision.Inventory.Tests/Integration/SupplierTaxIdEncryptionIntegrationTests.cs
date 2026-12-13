using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Inventory.Domain.Suppliers;
using TaxVision.Inventory.Infrastructure.Persistence;
using TaxVision.Inventory.Infrastructure.Security;
using Xunit;

namespace TaxVision.Inventory.Tests.Integration;

/// <summary>F3-01 (D-70): el Tax ID del proveedor se guarda cifrado, con versión de clave, contra SQL Server real.</summary>
public sealed class SupplierTaxIdEncryptionIntegrationTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly string _oldKey = NewKey();
    private readonly string _newKey = NewKey();

    [Fact(Timeout = 120_000)]
    public async Task The_tax_id_is_stored_encrypted_and_read_back()
    {
        var protector = Protector(_oldKey, 1);
        var id = await SeedAsync(protector, "12-3456789");

        Assert.StartsWith("rv1:1:", await StoredAsync(id));
        Assert.Equal("12-3456789", await ReadAsync(protector, id));
    }

    [Fact(Timeout = 120_000)]
    public async Task The_job_encrypts_tax_ids_left_in_clear()
    {
        var protector = Protector(_oldKey, 1);
        var id = await SeedAsync(protector, "98-7654321");
        await ExecuteAsync($"UPDATE dbo.Suppliers SET TaxId = '98-7654321' WHERE Id = '{id}'");
        Assert.Equal("98-7654321", await ReadAsync(protector, id));

        Assert.True(await Store(protector, 1).EncryptPendingAsync(100, onlyTenantId: _tenantId) >= 1);

        Assert.StartsWith("rv1:1:", await StoredAsync(id));
        Assert.Equal("98-7654321", await ReadAsync(protector, id));
    }

    [Fact(Timeout = 120_000)]
    public async Task A_new_key_reads_the_old_one_and_the_job_moves_it_to_the_new_one()
    {
        var id = await SeedAsync(Protector(_oldKey, 1), "11-1111111");
        var rotated = Protector(_newKey, 2, _oldKey, 1);

        Assert.Equal("11-1111111", await ReadAsync(rotated, id));
        Assert.True(await Store(rotated, 2).EncryptPendingAsync(100, onlyTenantId: _tenantId) >= 1);

        Assert.StartsWith("rv1:2:", await StoredAsync(id));
        Assert.Equal("11-1111111", await ReadAsync(Protector(_newKey, 2), id));
    }

    [Fact(Timeout = 120_000)]
    public async Task A_tax_id_under_an_unknown_key_fails_instead_of_showing_the_cipher()
    {
        var id = await SeedAsync(Protector(_oldKey, 1), "22-2222222");

        await Assert.ThrowsAnyAsync<Exception>(() => ReadAsync(Protector(_newKey, 2), id));
    }

    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static AesGcmRotatingSecretProtector Protector(
        string key,
        short version,
        string? previous = null,
        short? previousVersion = null
    ) => new(Options(key, version, previous, previousVersion));

    private static IOptions<RotatingSecretProtectionOptions> Options(
        string key,
        short version,
        string? previous = null,
        short? previousVersion = null
    ) =>
        Microsoft.Extensions.Options.Options.Create(
            new RotatingSecretProtectionOptions
            {
                MasterKey = key,
                MasterKeyVersion = version,
                PreviousMasterKey = previous,
                PreviousMasterKeyVersion = previousVersion,
            }
        );

    private SupplierTaxIdEncryptionStore Store(AesGcmRotatingSecretProtector protector, short version) =>
        new(Context(protector), Options(_newKey, version));

    private InventoryDbContext Context(AesGcmRotatingSecretProtector protector) =>
        new(
            new DbContextOptionsBuilder<InventoryDbContext>()
                .UseSqlServer(InventoryIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(_tenantId),
            protector
        );

    private async Task<Guid> SeedAsync(AesGcmRotatingSecretProtector protector, string taxId)
    {
        var supplier = Supplier
            .Create(_tenantId, Guid.NewGuid(), $"Vendor {Guid.NewGuid():N}", null, null, null, null, taxId, Now)
            .Value;
        await using var db = Context(protector);
        db.Suppliers.Add(supplier);
        await db.SaveChangesAsync();
        return supplier.Id;
    }

    private async Task<string?> ReadAsync(AesGcmRotatingSecretProtector protector, Guid id)
    {
        await using var db = Context(protector);
        return (await db.Suppliers.AsNoTracking().SingleAsync(s => s.Id == id)).TaxId;
    }

    private static async Task<string?> StoredAsync(Guid id)
    {
        await using var connection = new SqlConnection(InventoryIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand($"SELECT TaxId FROM dbo.Suppliers WHERE Id = '{id}'", connection);
        return (string?)await command.ExecuteScalarAsync();
    }

    private static async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(InventoryIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
