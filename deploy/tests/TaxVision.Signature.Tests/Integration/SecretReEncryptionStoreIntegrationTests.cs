using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Security;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Domain.Settings;
using TaxVision.Signature.Infrastructure.Persistence;
using TaxVision.Signature.Infrastructure.Security;
using Xunit;

namespace TaxVision.Signature.Tests.Integration;

// F3-01 (D-69): el secreto de auditoría y el PTIN/EFIN cifrados con la clave anterior pasan a la clave propia.
public sealed class SecretReEncryptionStoreIntegrationTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly ISecretProtector _previousOnly;
    private readonly ISecretProtector _currentOnly;
    private readonly AesGcmSecretProtector _rotating;

    // Un protector por clave y por prueba: el modelo de EF se arma una vez por protector.
    public SecretReEncryptionStoreIntegrationTests()
    {
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var newKey = RandomNumberGenerator.GetBytes(32);
        _previousOnly = new AesGcmSecretProtector(oldKey);
        _currentOnly = new AesGcmSecretProtector(newKey);
        _rotating = new AesGcmSecretProtector(newKey, oldKey);
    }

    [Fact(Timeout = 120_000)]
    public async Task The_audit_secret_is_re_encrypted_with_the_same_plaintext()
    {
        var auditSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var stored = _previousOnly.Protect(auditSecret);
        var settingsId = await SeedSettingsAsync(stored);

        var moved = await Store().ReEncryptAsync(100, _tenantId);

        Assert.Equal(1, moved);
        var raw = await RawAsync(
            "SELECT AuditSecretEncrypted FROM dbo.TenantSignatureSettings WHERE Id = @id",
            settingsId
        );
        Assert.NotEqual(stored, raw);
        // Mismo secreto en claro: las entradas de auditoría ya firmadas siguen verificando.
        Assert.True(_currentOnly.TryUnprotect(raw, out var plain, out _));
        Assert.Equal(auditSecret, plain);
        Assert.Equal(0, await Store().ReEncryptAsync(100, _tenantId));
    }

    [Fact(Timeout = 120_000)]
    public async Task Preparer_identifiers_under_the_previous_key_are_re_encrypted_with_the_current_key()
    {
        var first = await SeedRequestAsync("P12345678");
        var second = await SeedRequestAsync("P87654321");
        var third = await SeedRequestAsync("P11223344");

        // Lote de 2 sobre 3 filas: recorre más de una página.
        var moved = await Store().ReEncryptAsync(2, _tenantId);

        Assert.Equal(3, moved);
        Assert.Equal("P12345678", await ReadPreparerWithCurrentKeyOnlyAsync(first));
        Assert.Equal("P87654321", await ReadPreparerWithCurrentKeyOnlyAsync(second));
        Assert.Equal("P11223344", await ReadPreparerWithCurrentKeyOnlyAsync(third));
        Assert.Equal(0, await Store().ReEncryptAsync(2, _tenantId));
    }

    [Fact(Timeout = 120_000)]
    public async Task Without_a_previous_key_nothing_changes()
    {
        var stored = _previousOnly.Protect("audit-secret");
        var settingsId = await SeedSettingsAsync(stored);
        var requestId = await SeedRequestAsync("P12345678");
        var preparer = await RawAsync(PreparerSql, requestId);

        var moved = await new SecretReEncryptionStore(Context(null), (ISecretReProtector)_currentOnly).ReEncryptAsync(
            100,
            _tenantId
        );

        Assert.Equal(0, moved);
        Assert.Equal(
            stored,
            await RawAsync("SELECT AuditSecretEncrypted FROM dbo.TenantSignatureSettings WHERE Id = @id", settingsId)
        );
        Assert.Equal(preparer, await RawAsync(PreparerSql, requestId));
    }

    private const string PreparerSql = "SELECT Preparer_PtinOrEfin FROM dbo.SignatureRequests WHERE Id = @id";

    private SecretReEncryptionStore Store() => new(Context(null), _rotating);

    private async Task<Guid> SeedSettingsAsync(string auditSecretEncrypted)
    {
        await using var db = Context(null);
        var settings = TenantSignatureSettings.CreateForNewTenant(_tenantId, auditSecretEncrypted).Value;
        db.TenantSignatureSettings.Add(settings);
        await db.SaveChangesAsync();
        return settings.Id;
    }

    // El convertidor guarda el PTIN/EFIN con la clave anterior, como quedó antes del cambio.
    private async Task<Guid> SeedRequestAsync(string ptin)
    {
        await using var db = Context(_previousOnly);
        var request = SignatureRequest
            .CreateDraft(
                TestSignatureLimits.Default,
                tenantId: _tenantId,
                createdByUserId: Guid.NewGuid(),
                title: "Preparer re-encryption",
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

    private async Task<string?> ReadPreparerWithCurrentKeyOnlyAsync(Guid requestId)
    {
        await using var db = Context(_currentOnly);
        var request = await db.SignatureRequests.AsNoTracking().SingleAsync(r => r.Id == requestId);
        return request.Preparer?.PtinOrEfin;
    }

    private static async Task<string?> RawAsync(string sql, Guid id)
    {
        await using var connection = new SqlConnection(SignatureIntegrationDatabase.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@id", id);
        return await command.ExecuteScalarAsync() as string;
    }

    private SignatureDbContext Context(ISecretProtector? protector) =>
        new(
            new DbContextOptionsBuilder<SignatureDbContext>()
                .UseSqlServer(SignatureIntegrationDatabase.ConnectionString)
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
