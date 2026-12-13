using System.Security.Cryptography;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Persistence;

namespace TaxVision.Connectors.Infrastructure.Security;

/// <summary>Un pase: secretos que pasaron a la clave actual y los que tienen una versión sin clave configurada.</summary>
public sealed record ConnectorSecretReEncryptionResult(short CurrentKeyVersion, long ReEncrypted, long Unreadable);

/// <summary>
/// D-69: pasa a la clave actual las contraseñas IMAP/SMTP, los tokens OAuth y las apps de los proveedores cifrados
/// con otra versión, para poder retirar la anterior. Recorre todas las cuentas por lotes (keyset por Id). Cada secreto se escribe solo si sigue
/// igual a lo leído: no pisa un cambio hecho en medio. Sin clave anterior configurada no hace nada. Idempotente.
/// </summary>
public sealed class ConnectorSecretReEncryptionStore(
    ConnectorsDbContext db,
    IEncryptedSecretProtector protector,
    IOptions<RotatingSecretProtectionOptions> options
)
{
    // Tabla, prefijo de columnas y filtro por cuenta. Nombres fijos: nunca vienen de afuera.
    private static readonly (string Table, string Prefix, string AccountFilter)[] Columns =
    [
        ("ImapCredentials", "Password", "AccountId = @account"),
        ("SmtpCredentials", "Password", "AccountId = @account"),
        ("OAuthTokens", "AccessToken", "ConnectionId IN (SELECT Id FROM OAuthConnections WHERE AccountId = @account)"),
        ("OAuthTokens", "RefreshToken", "ConnectionId IN (SELECT Id FROM OAuthConnections WHERE AccountId = @account)"),
        // Apps de la plataforma: no son de ningún buzón.
        ("MailProviderApps", "ClientSecret", "@account IS NULL"),
        ("MailProviderApps", "NotificationSecret", "@account IS NULL"),
    ];

    /// <param name="onlyAccountId">Solo para pruebas: limita el pase a un buzón.</param>
    public async Task<ConnectorSecretReEncryptionResult> ReEncryptAsync(
        int batchSize,
        Guid? onlyAccountId = null,
        CancellationToken ct = default
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        var current = options.Value.MasterKeyVersion;
        if (string.IsNullOrWhiteSpace(options.Value.PreviousMasterKey))
            return new ConnectorSecretReEncryptionResult(current, 0, 0);

        long reEncrypted = 0;
        long unreadable = 0;
        foreach (var (table, prefix, accountFilter) in Columns)
        {
            var (done, skipped) = await ReEncryptColumnAsync(
                table,
                prefix,
                onlyAccountId is null ? null : accountFilter,
                onlyAccountId,
                current,
                batchSize,
                ct
            );
            reEncrypted += done;
            unreadable += skipped;
        }
        return new ConnectorSecretReEncryptionResult(current, reEncrypted, unreadable);
    }

    private async Task<(long ReEncrypted, long Unreadable)> ReEncryptColumnAsync(
        string table,
        string prefix,
        string? accountFilter,
        Guid? accountId,
        short current,
        int batchSize,
        CancellationToken ct
    )
    {
        var select =
            $"SELECT TOP ({batchSize}) Id, {prefix}Ciphertext AS Ciphertext, {prefix}Nonce AS Nonce, "
            + $"{prefix}Tag AS Tag, {prefix}KeyVersion AS KeyVersion FROM {table} "
            + $"WHERE {prefix}KeyVersion <> @current AND Id > @after"
            + (accountFilter is null ? "" : $" AND {accountFilter}")
            + " ORDER BY Id";
        var update =
            $"UPDATE {table} SET {prefix}Ciphertext = @ciphertext, {prefix}Nonce = @nonce, {prefix}Tag = @tag, "
            + $"{prefix}KeyVersion = @version WHERE Id = @id AND {prefix}KeyVersion = @oldVersion "
            + $"AND {prefix}Ciphertext = @oldCiphertext";

        long reEncrypted = 0;
        long unreadable = 0;
        var after = Guid.Empty;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var parameters = new List<SqlParameter> { new("@current", current), new("@after", after) };
            if (accountFilter is not null)
                parameters.Add(new SqlParameter("@account", accountId!.Value));
            var batch = await db.Database.SqlQueryRaw<SecretRow>(select, [.. parameters]).ToListAsync(ct);
            if (batch.Count == 0)
                return (reEncrypted, unreadable);

            foreach (var row in batch)
            {
                EncryptedSecret fresh;
                try
                {
                    var stored = EncryptedSecret.Create(row.Ciphertext, row.Nonce, row.Tag, row.KeyVersion);
                    if (stored.IsFailure)
                    {
                        unreadable++;
                        continue;
                    }
                    fresh = protector.Protect(protector.Unprotect(stored.Value));
                }
                catch (CryptographicException)
                {
                    // Versión sin clave configurada: queda como está y se informa.
                    unreadable++;
                    continue;
                }

                // Sin cancelación a mitad de escritura: lo leído se termina de guardar.
                reEncrypted += await db.Database.ExecuteSqlRawAsync(
                    update,
                    [
                        new SqlParameter("@ciphertext", fresh.Ciphertext),
                        new SqlParameter("@nonce", fresh.Nonce),
                        new SqlParameter("@tag", fresh.Tag),
                        new SqlParameter("@version", fresh.KeyVersion),
                        new SqlParameter("@id", row.Id),
                        new SqlParameter("@oldVersion", row.KeyVersion),
                        new SqlParameter("@oldCiphertext", row.Ciphertext),
                    ],
                    CancellationToken.None
                );
            }
            after = batch[^1].Id;
        }
    }

    private sealed class SecretRow
    {
        public Guid Id { get; init; }
        public byte[] Ciphertext { get; init; } = [];
        public byte[] Nonce { get; init; } = [];
        public byte[] Tag { get; init; } = [];
        public short KeyVersion { get; init; }
    }
}
