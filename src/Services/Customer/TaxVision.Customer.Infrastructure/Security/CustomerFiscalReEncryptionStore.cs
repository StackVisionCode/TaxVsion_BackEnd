using System.Linq.Expressions;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers.FiscalProfiles;
using TaxVision.Customer.Infrastructure.Persistence;

namespace TaxVision.Customer.Infrastructure.Security;

/// <summary>
/// Conteo y re-cifrado del ciphertext fiscal de Customer (B-9/X-9). Recorre por lotes los perfiles fiscales
/// de cliente y de relación cuya versión de clave no es la actual y los re-cifra con la primitiva compartida
/// <see cref="SensitiveDataReEncryptor"/> (descifra con la versión del blob, re-cifra con la actual) recomputando
/// el blind index con la clave actual. Las cifras bancarias del refund (sin blind index) se re-cifran en el
/// mismo pase. Commitea cada lote y limpia el tracker: una interrupción deja lo hecho y el resto se retoma solo
/// —las filas re-cifradas quedan en la versión actual y salen del filtro—. Idempotente y reanudable sin cursor.
/// </summary>
public sealed class CustomerFiscalReEncryptionStore(
    CustomerDbContext db,
    ISensitiveDataProtector protector,
    SensitiveDataReEncryptor reEncryptor,
    IOptions<RotatingSecretProtectionOptions> options
) : ICustomerFiscalCiphertextStore
{
    // Tope de lotes por tabla para no quedar en bucle si una fila sigue en conflicto por escritura concurrente.
    private const int MaxBatchesPerTable = 100_000;

    private short CurrentVersion => options.Value.MasterKeyVersion;

    public async Task<IReadOnlyDictionary<short, long>> CountByKeyVersionAsync(CancellationToken ct = default)
    {
        var totals = new Dictionary<short, long>();

        await AccumulateAsync(
            db.CustomerFiscalProfiles.IgnoreQueryFilters().GroupBy(fp => fp.TaxIdentifierKeyVersion),
            totals,
            ct
        );
        await AccumulateAsync(
            db.CustomerRelationFiscalProfiles.IgnoreQueryFilters().GroupBy(fp => fp.TaxIdentifierKeyVersion),
            totals,
            ct
        );

        return totals;
    }

    public async Task<CustomerFiscalReEncryptionReport> ReEncryptToCurrentAsync(
        int batchSize,
        CancellationToken ct = default
    )
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));

        var current = CurrentVersion;
        var tables = new List<CustomerFiscalTableReEncryption>
        {
            new(
                "CustomerFiscalProfiles",
                await ReEncryptTableAsync(
                    () =>
                        db
                            .CustomerFiscalProfiles.IgnoreQueryFilters()
                            .Where(fp => fp.TaxIdentifierKeyVersion != current)
                            .OrderBy(fp => fp.Id)
                            .Take(batchSize),
                    profile =>
                    {
                        // D-4: con el SSN pendiente solo hay banco que re-cifrar.
                        if (profile.TaxIdentifierCipher is { } cipher)
                        {
                            var re = reEncryptor.ReEncrypt(cipher, profile.TenantId);
                            profile.ReEncryptTaxIdentifier(re.Cipher, re.BlindIndex, current);
                        }
                        else
                        {
                            profile.AdoptKeyVersion(current);
                        }
                        // Las cifras bancarias (sin blind index) viajan con la fila: se refrescan a la clave actual.
                        if (profile.RefundBankAccountCipher is not null || profile.RefundBankRoutingCipher is not null)
                            profile.ReEncryptRefundBank(
                                ReEncryptBank(profile.RefundBankAccountCipher),
                                ReEncryptBank(profile.RefundBankRoutingCipher)
                            );
                        if (profile.PriorYearAgiCipher is not null)
                            profile.ReEncryptAgi(ReEncryptBank(profile.PriorYearAgiCipher));
                    },
                    ct
                )
            ),
            new(
                "CustomerRelationFiscalProfiles",
                await ReEncryptTableAsync(
                    () =>
                        db
                            .CustomerRelationFiscalProfiles.IgnoreQueryFilters()
                            .Where(fp => fp.TaxIdentifierKeyVersion != current)
                            .OrderBy(fp => fp.Id)
                            .Take(batchSize),
                    profile =>
                    {
                        var re = reEncryptor.ReEncrypt(profile.TaxIdentifierCipher, profile.TenantId);
                        profile.ReEncryptTaxIdentifier(re.Cipher, re.BlindIndex, current);
                    },
                    ct
                )
            ),
        };

        return new CustomerFiscalReEncryptionReport(current, tables);
    }

    // F3-01 (D-67): la fecha vieja en claro pasa a la columna cifrada; la huella la pone el contexto al guardar.
    public async Task<long> MoveLegacyDateOfBirthAsync(int batchSize, CancellationToken ct = default)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));

        var customers = await MoveLegacyDateOfBirthAsync(
            () => db.Customers.IgnoreQueryFilters(),
            customer => customer.Id,
            customer => customer.DateOfBirth,
            batchSize,
            ct
        );
        var relations = await MoveLegacyDateOfBirthAsync(
            () => db.CustomerRelations.IgnoreQueryFilters(),
            relation => relation.Id,
            relation => relation.DateOfBirth,
            batchSize,
            ct
        );
        return customers + relations;
    }

    private async Task<long> MoveLegacyDateOfBirthAsync<TEntity>(
        Func<IQueryable<TEntity>> source,
        Expression<Func<TEntity, Guid>> id,
        Expression<Func<TEntity, DateOnly?>> dateOfBirth,
        int batchSize,
        CancellationToken ct
    )
        where TEntity : class
    {
        long total = 0;
        while (true)
        {
            var batch = await source()
                .Where(entity => EF.Property<DateOnly?>(entity, DateOfBirthColumns.Legacy) != null)
                .OrderBy(id)
                .Take(batchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
                return total;

            foreach (var entity in batch)
            {
                var entry = db.Entry(entity);
                var legacy = entry.Property<DateOnly?>(DateOfBirthColumns.Legacy);
                var current = entry.Property(dateOfBirth);
                // Si alguien ya escribió una fecha nueva, esa gana.
                current.CurrentValue ??= legacy.CurrentValue;
                current.IsModified = true;
                legacy.CurrentValue = null;
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += batch.Count;
        }
    }

    // F3-01 (D-69): la fecha cifrada con otra clave (o guardada en claro) se reescribe con la actual; al marcarla
    // cambiada, el contexto recalcula su huella. onlyTenantId: el job pasa null; las pruebas acotan a la suya.
    public async Task<long> ReEncryptDateOfBirthAsync(
        int batchSize,
        CancellationToken ct = default,
        Guid? onlyTenantId = null
    )
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        // Cabecera del cifrado: 0x01 | versión (2 bytes, big endian).
        var header = new byte[] { 0x01, (byte)(CurrentVersion >> 8), (byte)CurrentVersion };

        var customers = await ReEncryptDateOfBirthAsync(
            "Customers",
            db.Customers.IgnoreQueryFilters(),
            c => c.Id,
            c => c.DateOfBirth,
            header,
            batchSize,
            onlyTenantId,
            ct
        );
        var relations = await ReEncryptDateOfBirthAsync(
            "CustomerRelations",
            db.CustomerRelations.IgnoreQueryFilters(),
            r => r.Id,
            r => r.DateOfBirth,
            header,
            batchSize,
            onlyTenantId,
            ct
        );
        return customers + relations;
    }

    private async Task<long> ReEncryptDateOfBirthAsync<TEntity>(
        string table,
        IQueryable<TEntity> source,
        Expression<Func<TEntity, Guid>> id,
        Expression<Func<TEntity, DateOnly?>> dateOfBirth,
        byte[] header,
        int batchSize,
        Guid? onlyTenantId,
        CancellationToken ct
    )
        where TEntity : class
    {
        // El nombre de la tabla es fijo (nunca viene de afuera); los valores van como parámetros.
        var sql =
            $"SELECT TOP (@take) Id AS Value FROM dbo.{table} WHERE DateOfBirthCipher IS NOT NULL "
            + "AND SUBSTRING(DateOfBirthCipher, 1, 3) <> @header "
            + (onlyTenantId is null ? "" : "AND TenantId = @tenant ")
            + "ORDER BY Id";
        long total = 0;
        var seen = new HashSet<Guid>();
        var getId = id.Compile();
        while (true)
        {
            var parameters = new List<SqlParameter>
            {
                new("@take", batchSize),
                new("@header", System.Data.SqlDbType.VarBinary, 3) { Value = header },
            };
            if (onlyTenantId is { } tenantId)
                parameters.Add(new SqlParameter("@tenant", tenantId));
            var ids = await db.Database.SqlQueryRaw<Guid>(sql, [.. parameters]).ToListAsync(ct);
            if (ids.Count == 0 || !ids.Any(seen.Add))
                return total;

            var batch = await source.Where(BuildContains(id, ids)).ToListAsync(ct);
            foreach (var entity in batch)
                db.Entry(entity).Property(dateOfBirth).IsModified = true;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += batch.Count(entity => ids.Contains(getId(entity)));
        }
    }

    private static Expression<Func<TEntity, bool>> BuildContains<TEntity>(
        Expression<Func<TEntity, Guid>> id,
        List<Guid> ids
    ) =>
        Expression.Lambda<Func<TEntity, bool>>(
            Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.Contains),
                [typeof(Guid)],
                Expression.Constant(ids),
                id.Body
            ),
            id.Parameters
        );

    // F3-01 (SP-30): el AGI que quedó en claro pasa a cifrado, por lotes y una sola vez.
    public async Task<long> MoveLegacyAgiAsync(int batchSize, CancellationToken ct = default)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));

        return await ReEncryptTableAsync(
            () =>
                db
                    .CustomerFiscalProfiles.IgnoreQueryFilters()
                    .Where(fp => fp.LegacyPriorYearAgi != null)
                    .OrderBy(fp => fp.Id)
                    .Take(batchSize),
            profile => FiscalAgi.MoveLegacy(profile, protector),
            ct
        );
    }

    private byte[]? ReEncryptBank(byte[]? cipher) =>
        cipher is null ? null : protector.Protect(protector.Unprotect(cipher));

    private async Task<long> ReEncryptTableAsync<TEntity>(
        Func<IQueryable<TEntity>> batchQuery,
        Action<TEntity> reEncrypt,
        CancellationToken ct
    )
        where TEntity : class
    {
        long total = 0;
        for (var iteration = 0; iteration < MaxBatchesPerTable; iteration++)
        {
            // La cancelación se honra entre lotes y al leer; un lote ya leído se commitea entero. Así el apagado
            // nunca corta un SaveChanges a mitad (eso envenena la conexión del pool) y lo hecho queda firme.
            ct.ThrowIfCancellationRequested();
            var batch = await batchQuery().ToListAsync(CancellationToken.None);
            if (batch.Count == 0)
                return total;

            foreach (var entity in batch)
                reEncrypt(entity);

            await db.SaveChangesAsync(CancellationToken.None);
            total += batch.Count;
            // El tracker no debe crecer entre lotes: ya está persistido.
            db.ChangeTracker.Clear();
        }
        return total;
    }

    private static async Task AccumulateAsync<TEntity>(
        IQueryable<IGrouping<short, TEntity>> grouped,
        Dictionary<short, long> totals,
        CancellationToken ct
    )
    {
        var counts = await grouped
            .Select(group => new { Version = group.Key, Count = group.LongCount() })
            .ToListAsync(ct);
        foreach (var row in counts)
            totals[row.Version] = totals.GetValueOrDefault(row.Version) + row.Count;
    }
}
