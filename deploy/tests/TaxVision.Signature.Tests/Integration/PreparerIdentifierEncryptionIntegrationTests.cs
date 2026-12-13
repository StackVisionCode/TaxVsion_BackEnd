using System.Text;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Infrastructure.Persistence;
using TaxVision.Signature.Infrastructure.Security;
using Xunit;

namespace TaxVision.Signature.Tests.Integration;

// F3-01 (SP-31): el PTIN/EFIN del preparador no queda legible en la base; el que estaba en claro lo cifra el job.
public sealed class PreparerIdentifierEncryptionIntegrationTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly ISecretProtector _protector = new PrefixProtector();

    [Fact(Timeout = 120_000)]
    public async Task A_preparer_identifier_is_stored_encrypted_and_read_back_in_clear()
    {
        var requestId = await SeedAsync("P12345678");

        Assert.NotEqual("P12345678", await RawAsync(requestId));
        Assert.Equal("P12345678", await ReadAsync(requestId));
    }

    [Fact(Timeout = 120_000)]
    public async Task The_job_encrypts_a_preparer_identifier_left_in_clear()
    {
        var requestId = await SeedAsync("P12345678");
        await ExecuteAsync(
            $"UPDATE dbo.SignatureRequests SET Preparer_PtinOrEfin = 'P87654321' WHERE Id = '{requestId}'"
        );
        Assert.Equal("P87654321", await ReadAsync(requestId));

        var moved = await new PreparerIdentifierEncryptionStore(Context()).EncryptLegacyAsync(100);

        Assert.True(moved >= 1);
        Assert.NotEqual("P87654321", await RawAsync(requestId));
        Assert.Equal("P87654321", await ReadAsync(requestId));
        Assert.Equal(0, await new PreparerIdentifierEncryptionStore(Context()).EncryptLegacyAsync(100));
    }

    [Fact(Timeout = 120_000)]
    public async Task A_cipher_that_does_not_decrypt_fails_instead_of_showing_the_cipher()
    {
        var requestId = await SeedAsync("P12345678");
        await ExecuteAsync(
            $"UPDATE dbo.SignatureRequests SET Preparer_PtinOrEfin = 'c2VjcmV0LXdpdGgtYW5vdGhlci1rZXktMDEyMzQ1Njc4OQ==' WHERE Id = '{requestId}'"
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(requestId));
    }

    private async Task<Guid> SeedAsync(string ptin)
    {
        await using var db = Context();
        var request = SignatureRequest
            .CreateDraft(
                TestSignatureLimits.Default,
                tenantId: _tenantId,
                createdByUserId: Guid.NewGuid(),
                title: "Preparer encryption",
                description: null,
                category: "ConsentToDisclose",
                originalFileId: Guid.NewGuid(),
                tokenExpirationHours: 72,
                requiresSequentialSigning: false,
                requiresConsent: false,
                generateCertificate: false
            )
            .Value;
        Assert.True(
            request.SetPreparer(PreparerInfo.Create(ptin, "Ana Preparer", null, Guid.NewGuid()).Value).IsSuccess
        );
        db.SignatureRequests.Add(request);
        await db.SaveChangesAsync();
        return request.Id;
    }

    private async Task<string?> ReadAsync(Guid requestId)
    {
        await using var db = Context();
        var request = await db.SignatureRequests.AsNoTracking().SingleAsync(r => r.Id == requestId);
        return request.Preparer?.PtinOrEfin;
    }

    private async Task<string?> RawAsync(Guid requestId)
    {
        await using var connection = new SqlConnection(SignatureIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Preparer_PtinOrEfin FROM dbo.SignatureRequests WHERE Id = @id";
        command.Parameters.AddWithValue("@id", requestId);
        return await command.ExecuteScalarAsync() as string;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(SignatureIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private SignatureDbContext Context() =>
        new(
            new DbContextOptionsBuilder<SignatureDbContext>()
                .UseSqlServer(SignatureIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(_tenantId),
            _protector
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid value) { }
    }

    // Cifrado de prueba reversible: basta para ver que la columna no guarda el valor en claro.
    private sealed class PrefixProtector : ISecretProtector
    {
        // Como el AES-GCM real, la salida siempre mide más que un PTIN/EFIN.
        private const string Prefix = "encrypted-preparer-id:";

        public string Protect(string plaintext) => Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));

        public bool TryUnprotect(string? protectedValue, out string plaintext, out SecretUnprotectFailure failure)
        {
            plaintext = string.Empty;
            if (string.IsNullOrWhiteSpace(protectedValue))
            {
                failure = SecretUnprotectFailure.NoValueStored;
                return false;
            }
            if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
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
