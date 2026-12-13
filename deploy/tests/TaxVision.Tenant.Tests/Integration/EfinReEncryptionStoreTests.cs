using System.Data.Common;
using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Tenant.Domain.Compliance;
using TaxVision.Tenant.Domain.ValueObjects;
using TaxVision.Tenant.Infrastructure.Persistence;
using TaxVision.Tenant.Infrastructure.Security;
using DomainTenant = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Integration;

/// <summary>
/// D-69: el EFIN guardado con la clave anterior pasa a la actual y la clave nueva sola lo lee. Base temporal, dentro de
/// una transacción que se revierte; el pase se limita a los tenants de la prueba.
/// </summary>
public sealed class EfinReEncryptionStoreTests : IAsyncLifetime
{
    private const string EfinValue = "123456";
    private readonly string _oldKey = NewKey();
    private readonly string _newKey = NewKey();

    private SqlConnection _connection = default!;
    private DbTransaction _transaction = default!;

    public async Task InitializeAsync()
    {
        _connection = new SqlConnection(TenantIntegrationDatabase.ConnectionString);
        await _connection.OpenAsync();
        _transaction = await _connection.BeginTransactionAsync();
    }

    public async Task DisposeAsync()
    {
        await _transaction.RollbackAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Efin_under_the_previous_key_is_re_encrypted_and_the_new_key_alone_reads_it()
    {
        var tenantId = await SeedEfinAsync();
        var otherTenantId = await SeedEfinAsync();

        await using var db = NewContext();
        var store = NewStore(db, Options(_newKey, 2, _oldKey, 1));
        var first = await store.ReEncryptAsync(batchSize: 1, onlyTenantId: tenantId);
        var second = await store.ReEncryptAsync(batchSize: 1, onlyTenantId: tenantId);

        Assert.Equal(1, first.ReEncrypted);
        Assert.Equal(0, second.ReEncrypted);

        await using var check = NewContext();
        var stored = await check
            .OfficeCompliances.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(c => c.TenantId == tenantId);
        Assert.Equal(2, stored.Efin!.KeyVersion);
        Assert.Equal("56", stored.Efin.LastDigits);
        var newKeyOnly = new EfinProtector(new AesGcmRotatingSecretProtector(Options(_newKey, 2)));
        Assert.Equal(EfinValue, newKeyOnly.Reveal(stored.Efin));

        // Fuera del alcance de la prueba no se toca nada.
        var other = await check
            .OfficeCompliances.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(c => c.TenantId == otherTenantId);
        Assert.Equal(1, other.Efin!.KeyVersion);
    }

    [Fact]
    public async Task Without_a_previous_key_nothing_is_re_encrypted()
    {
        var tenantId = await SeedEfinAsync();

        await using var db = NewContext();
        var result = await NewStore(db, Options(_newKey, 2)).ReEncryptAsync(batchSize: 10, onlyTenantId: tenantId);

        Assert.Equal(0, result.ReEncrypted);
        await using var check = NewContext();
        var stored = await check
            .OfficeCompliances.IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(c => c.TenantId == tenantId);
        Assert.Equal(1, stored.Efin!.KeyVersion);
    }

    private static EfinReEncryptionStore NewStore(
        TenantDbContext db,
        IOptions<RotatingSecretProtectionOptions> options
    ) => new(db, new AesGcmRotatingSecretProtector(options), options);

    private async Task<Guid> SeedEfinAsync()
    {
        var oldKeyOnly = new EfinProtector(new AesGcmRotatingSecretProtector(Options(_oldKey, 1)));
        var tenant = DomainTenant.Create("Efin Tax", $"ef-{Guid.NewGuid():N}"[..20], "Etc/UTC", DateTime.UtcNow).Value;
        var compliance = OfficeCompliance.CreateEmpty(tenant.Id);
        compliance.Update(
            new OfficeComplianceDraft(null, null, null, null, null, 7),
            EfinChange.Replace(oldKeyOnly.Protect(Efin.Create(EfinValue).Value)),
            Guid.NewGuid(),
            DateTime.UtcNow
        );

        await using var db = NewContext();
        db.Tenants.Add(tenant);
        db.OfficeCompliances.Add(compliance);
        await db.SaveChangesAsync();
        return tenant.Id;
    }

    private TenantDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<TenantDbContext>().UseSqlServer(_connection).Options;
        var db = new TenantDbContext(options, new NoTenantContext());
        db.Database.UseTransaction(_transaction);
        return db;
    }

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

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
