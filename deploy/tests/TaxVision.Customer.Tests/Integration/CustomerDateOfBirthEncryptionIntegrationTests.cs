using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers.FiscalProfiles;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Customers.ValueObjects;
using TaxVision.Customer.Domain.Relations;
using TaxVision.Customer.Infrastructure.Imports;
using TaxVision.Customer.Infrastructure.Persistence;
using TaxVision.Customer.Infrastructure.Security;
using Xunit;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Tests.Integration;

// F3-01 (D-67): la fecha de nacimiento del cliente y de sus dependientes no queda legible en la base,
// los duplicados por nombre + fecha se siguen encontrando y la fecha vieja en claro la cifra el job.
public sealed class CustomerDateOfBirthEncryptionIntegrationTests
{
    private static readonly DateOnly Birth = new(1984, 3, 17);
    private static readonly DateOnly ChildBirth = new(2016, 9, 2);

    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _byUser = Guid.NewGuid();
    private readonly IOptions<RotatingSecretProtectionOptions> _options;
    private readonly AesGcmSensitiveDataProtector _protector;

    public CustomerDateOfBirthEncryptionIntegrationTests()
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
    public async Task Birth_dates_are_stored_encrypted_and_read_back()
    {
        var (customerId, relationId) = await SeedAsync();

        Assert.Null(await ScalarAsync($"SELECT DateOfBirth FROM dbo.Customers WHERE Id = '{customerId}'"));
        Assert.NotNull(await ScalarAsync($"SELECT DateOfBirthCipher FROM dbo.Customers WHERE Id = '{customerId}'"));
        Assert.Null(await ScalarAsync($"SELECT DateOfBirth FROM dbo.CustomerRelations WHERE Id = '{relationId}'"));
        Assert.NotNull(
            await ScalarAsync($"SELECT DateOfBirthCipher FROM dbo.CustomerRelations WHERE Id = '{relationId}'")
        );

        await using var db = Context();
        var customer = await db.Customers.Include(c => c.Relations).SingleAsync(c => c.Id == customerId);
        Assert.Equal(Birth, customer.DateOfBirth);
        Assert.Equal(ChildBirth, Assert.Single(customer.Relations).DateOfBirth);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_duplicate_by_name_and_birth_date_is_still_found()
    {
        var (customerId, _) = await SeedAsync();

        await using var db = Context();
        var match = await new SqlServerCustomerDuplicateDetector(db, _protector).FindDuplicateAsync(
            _tenantId,
            CustomerDuplicateCandidate.For(null, null, PersonalName.Create("Dora", "Birthday").Value, null, Birth),
            null,
            CancellationToken.None
        );

        Assert.Equal(customerId, match?.ExistingCustomerId);
    }

    [Fact(Timeout = 120_000)]
    public async Task The_job_encrypts_birth_dates_left_in_clear()
    {
        var (customerId, relationId) = await SeedAsync();
        await ExecuteAsync(
            $"UPDATE dbo.Customers SET DateOfBirth = '1984-03-17', DateOfBirthCipher = NULL, DateOfBirthIndex = NULL WHERE Id = '{customerId}';"
                + $"UPDATE dbo.CustomerRelations SET DateOfBirth = '2016-09-02', DateOfBirthCipher = NULL WHERE Id = '{relationId}'"
        );

        var moved = await Store().MoveLegacyDateOfBirthAsync(100);

        Assert.True(moved >= 2);
        Assert.Null(await ScalarAsync($"SELECT DateOfBirth FROM dbo.Customers WHERE Id = '{customerId}'"));
        Assert.NotNull(await ScalarAsync($"SELECT DateOfBirthIndex FROM dbo.Customers WHERE Id = '{customerId}'"));
        Assert.Null(await ScalarAsync($"SELECT DateOfBirth FROM dbo.CustomerRelations WHERE Id = '{relationId}'"));
        await using var db = Context();
        var customer = await db.Customers.Include(c => c.Relations).SingleAsync(c => c.Id == customerId);
        Assert.Equal(Birth, customer.DateOfBirth);
        Assert.Equal(ChildBirth, Assert.Single(customer.Relations).DateOfBirth);
        Assert.Equal(0, await Store().MoveLegacyDateOfBirthAsync(100));
    }

    [Fact(Timeout = 120_000)]
    public async Task A_new_key_reads_old_birth_dates_and_the_job_moves_them_with_their_fingerprint()
    {
        var (customerId, relationId) = await SeedAsync();
        var oldIndex = await ScalarAsync($"SELECT DateOfBirthIndex FROM dbo.Customers WHERE Id = '{customerId}'");
        var newKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var rotatedOptions = Options.Create(
            new RotatingSecretProtectionOptions
            {
                MasterKey = newKey,
                MasterKeyVersion = 2,
                PreviousMasterKey = _options.Value.MasterKey,
                PreviousMasterKeyVersion = 1,
            }
        );
        var rotated = new AesGcmSensitiveDataProtector(rotatedOptions);

        var store = new CustomerFiscalReEncryptionStore(
            Context(rotated),
            rotated,
            new SensitiveDataReEncryptor(rotated),
            rotatedOptions
        );
        Assert.True(await store.ReEncryptDateOfBirthAsync(100, onlyTenantId: _tenantId) >= 2);

        var newOnly = new AesGcmSensitiveDataProtector(
            Options.Create(new RotatingSecretProtectionOptions { MasterKey = newKey, MasterKeyVersion = 2 })
        );
        await using (var db = Context(newOnly))
        {
            var customer = await db.Customers.Include(c => c.Relations).SingleAsync(c => c.Id == customerId);
            Assert.Equal(Birth, customer.DateOfBirth);
            Assert.Equal(ChildBirth, Assert.Single(customer.Relations).DateOfBirth);
            var match = await new SqlServerCustomerDuplicateDetector(db, newOnly).FindDuplicateAsync(
                _tenantId,
                CustomerDuplicateCandidate.For(null, null, PersonalName.Create("Dora", "Birthday").Value, null, Birth),
                null,
                CancellationToken.None
            );
            Assert.Equal(customerId, match?.ExistingCustomerId);
        }
        Assert.NotEqual(
            oldIndex,
            await ScalarAsync($"SELECT DateOfBirthIndex FROM dbo.Customers WHERE Id = '{customerId}'")
        );
        Assert.Equal(0, await store.ReEncryptDateOfBirthAsync(100, onlyTenantId: _tenantId));
        _ = relationId;
    }

    private async Task<(Guid CustomerId, Guid RelationId)> SeedAsync()
    {
        await using var db = Context();
        var customer = DomainCustomer
            .Register(
                _tenantId,
                CustomerKind.Individual,
                PersonalName.Create("Dora", "Birthday").Value,
                null,
                EmailAddress.Create($"dob-{Guid.NewGuid():N}@example.test").Value,
                null,
                Language.En,
                _byUser,
                dateOfBirth: Birth
            )
            .Value;
        var relation = customer
            .AddRelation(
                RelationshipKind.Child,
                RelationPurpose.Dependent,
                PersonalName.Create("Kid", "Birthday").Value,
                null,
                null,
                ChildBirth,
                null,
                _byUser
            )
            .Value;
        await db.Customers.AddAsync(customer);
        await db.SaveChangesAsync();
        return (customer.Id, relation.Id);
    }

    private static async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new SqlConnection(CustomerIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(CustomerIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private CustomerFiscalReEncryptionStore Store() =>
        new(Context(), _protector, new SensitiveDataReEncryptor(_protector), _options);

    private CustomerDbContext Context() => Context(_protector);

    private CustomerDbContext Context(AesGcmSensitiveDataProtector protector) =>
        new(
            new DbContextOptionsBuilder<CustomerDbContext>()
                .UseSqlServer(CustomerIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(_tenantId),
            protector
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid value) { }
    }
}
