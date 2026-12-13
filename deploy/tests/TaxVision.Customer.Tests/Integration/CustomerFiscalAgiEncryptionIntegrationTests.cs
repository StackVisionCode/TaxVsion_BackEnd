using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Customer.Application.Customers.FiscalProfiles;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.FiscalProfiles;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Security;
using Xunit;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Tests.Integration;

// F3-01 (SP-30): en la base el AGI no queda legible; el que estaba en claro lo cifra el job y vacía la columna.
public sealed class CustomerFiscalAgiEncryptionIntegrationTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _byUser = Guid.NewGuid();
    private readonly AesGcmSensitiveDataProtector _protector;
    private readonly IOptions<RotatingSecretProtectionOptions> _options;

    public CustomerFiscalAgiEncryptionIntegrationTests()
    {
        _options = Options.Create(
            new RotatingSecretProtectionOptions
            {
                MasterKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                MasterKeyVersion = 1,
            }
        );
        _protector = new AesGcmSensitiveDataProtector(_options);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_new_agi_is_never_stored_in_plain_text()
    {
        var customerId = await SeedAsync(FiscalAgi.Protect(48_250.75m, _protector));

        var (plain, cipher) = await RawAsync(customerId);

        Assert.Null(plain);
        Assert.NotNull(cipher);
        Assert.Equal(48_250.75m, FiscalAgi.Read(cipher, null, _protector));
    }

    [Fact(Timeout = 120_000)]
    public async Task The_job_moves_a_plain_agi_to_its_cipher()
    {
        var customerId = await SeedAsync(null);
        await ExecuteAsync(
            $"UPDATE dbo.CustomerFiscalProfiles SET PriorYearAgi = 61234.50 WHERE CustomerId = '{customerId}'"
        );

        var moved = await Store().MoveLegacyAgiAsync(100);

        Assert.True(moved >= 1);
        var (plain, cipher) = await RawAsync(customerId);
        Assert.Null(plain);
        Assert.Equal(61_234.50m, FiscalAgi.Read(cipher, null, _protector));
        Assert.Equal(0, await Store().MoveLegacyAgiAsync(100));
    }

    private async Task<Guid> SeedAsync(byte[]? agiCipher)
    {
        await using var db = Context();
        var name = PersonalName.Create("Agi", "Owner").Value;
        var email = EmailAddress.Create($"agi-{Guid.NewGuid():N}@example.test").Value;
        var customer = DomainCustomer
            .Register(_tenantId, CustomerKind.Individual, name, null, email, null, Language.En, _byUser)
            .Value;
        customer.SetFiscalProfileWithoutTaxIdentifier(
            FiscalSubjectKind.Individual,
            FilingStatus.Single,
            agiCipher,
            false,
            _byUser
        );
        await db.Customers.AddAsync(customer);
        await db.SaveChangesAsync();
        return customer.Id;
    }

    private async Task<(decimal? Plain, byte[]? Cipher)> RawAsync(Guid customerId)
    {
        await using var connection = new SqlConnection(CustomerIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT PriorYearAgi, PriorYearAgiCipher FROM dbo.CustomerFiscalProfiles WHERE CustomerId = @c";
        command.Parameters.AddWithValue("@c", customerId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (
            reader.IsDBNull(0) ? null : reader.GetDecimal(0),
            reader.IsDBNull(1) ? null : (byte[])reader.GetValue(1)
        );
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(CustomerIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private CustomerFiscalReEncryptionStore Store() =>
        new(Context(), _protector, new SensitiveDataReEncryptor(_protector), _options);

    private CustomerDbContext Context() =>
        new(
            new DbContextOptionsBuilder<CustomerDbContext>()
                .UseSqlServer(CustomerIntegrationDatabase.ConnectionString)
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
