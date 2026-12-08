extern alias BbTesting;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Purge;
using TaxVision.CloudStorage.Infrastructure.Purge;
using TaxVision.CloudStorage.Tests.Application;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>
/// V2-F5-L11 contra SQL real y almacenamiento falso: la purga borra solo la oficina pedida (filas y objetos), conserva
/// los recibos SaaS y los archivos con retención legal, y un reintento termina lo que faltó.
/// </summary>
public sealed class CloudStorageTenantPurgeConsumerTests : IAsyncLifetime
{
    // Candidata a excepción legal; decide el dueño.
    private static readonly string[] Retained = ["CloudStorageDmcaNotices"];

    // Sin TenantId: cuelgan de un enlace de la oficina.
    private static readonly string[] PurgedWithoutTenantId = ["ShareRecipients"];

    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _runId = Guid.NewGuid();
    private readonly string _connectionString = TemporaryDatabase.ConnectionStringFor(
        $"cst_purge_{Guid.NewGuid():N}"[..22]
    );
    private readonly CloudStorageOptions _options = new();
    private readonly FakeObjectStorage _storage = new();
    private TenantRowSeeder _seeder = null!;

    public async Task InitializeAsync()
    {
        await using (var db = TemporaryDatabase.NewContext(_connectionString, Guid.Empty))
            await db.Database.MigrateAsync();
        _seeder = new TenantRowSeeder(_connectionString);
        await _seeder.SeedAsync([_target, _other, PlatformTenant.Id]);
        await ExecuteAsync(
            """
            UPDATE dbo.Files SET FolderType = N'Documents', OwnerType = N'Tenant', Status = N'Available',
                StatusBeforeSoftDelete = NULL, IsLegalHeld = 0, MultipartUploadId = NULL, ScanReport = NULL
            """
        );
        foreach (var tenant in new[] { _target, _other })
        {
            await CopyFileAsync(tenant, "receipt", "FolderType = N'SaaSReceipts', OwnerType = N'SaaSPayment'");
            await CopyFileAsync(tenant, "held", "IsLegalHeld = 1");
        }
        foreach (var key in await ObjectKeysAsync(null))
            _storage.Existing.Add((_options.MainBucket, key));
    }

    public async Task DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await using var db = TemporaryDatabase.NewContext(_connectionString, Guid.Empty);
        await db.Database.EnsureDeletedAsync();
    }

    [Fact(Timeout = 120_000)]
    public async Task Deletes_only_the_target_tenant()
    {
        var expected = ExpectedPurgedTables();
        var targetKeys = await ObjectKeysAsync(_target);

        var ack = await PurgeAsync(_target, attempt: 1, _storage);

        Assert.NotNull(ack);
        Assert.Equal("CloudStorage", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_runId, ack.PurgeRunId);
        Assert.Equal(expected.Count, ack.DeletedRecords);
        // El archivo guardado y el que esperaba espacio.
        Assert.Equal(2, ack.DeletedFiles);
        Assert.Equal(
            new[] { TenantPurgeLegalExceptions.TaxOffixSaasReceipts, TenantPurgeLegalExceptions.LegalRecords },
            ack.RetainedLegalExceptions
        );

        Assert.Equal(2, _storage.DeletedAllVersions.Count);
        Assert.Single(_storage.DeletedAllVersions, d => d.Bucket == _options.HeldBucket);
        var deleted = Assert.Single(_storage.DeletedAllVersions, d => d.Bucket == _options.MainBucket);
        Assert.Contains(deleted.ObjectKey, targetKeys);
        Assert.DoesNotContain("-receipt", deleted.ObjectKey);
        Assert.DoesNotContain("-held", deleted.ObjectKey);
        Assert.Empty(_storage.Deleted);
        await AssertOnlyTargetPurgedAsync(expected);
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_is_harmless()
    {
        var expected = ExpectedPurgedTables();
        await PurgeAsync(_target, attempt: 1, _storage);

        var retry = await PurgeAsync(_target, attempt: 2, _storage);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(0, retry.DeletedFiles);
        Assert.Equal(_runId, retry.PurgeRunId);
        Assert.Equal(
            new[] { TenantPurgeLegalExceptions.TaxOffixSaasReceipts, TenantPurgeLegalExceptions.LegalRecords },
            retry.RetainedLegalExceptions
        );
        Assert.Equal(2, _storage.DeletedAllVersions.Count);
        await AssertOnlyTargetPurgedAsync(expected);
    }

    [Fact(Timeout = 120_000)]
    public async Task Storage_failure_keeps_the_rows_and_the_retry_finishes()
    {
        var expected = ExpectedPurgedTables();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PurgeAsync(_target, attempt: 1, new FailingStorage(_storage))
        );
        foreach (var table in _seeder.Tables)
            Assert.True(await _seeder.ExistsAsync(table, _target), $"{table}: deleted before the objects.");

        var retry = await PurgeAsync(_target, attempt: 2, _storage);

        Assert.NotNull(retry);
        Assert.Equal(expected.Count, retry.DeletedRecords);
        Assert.Equal(2, retry.DeletedFiles);
        await AssertOnlyTargetPurgedAsync(expected);
    }

    [Fact(Timeout = 120_000)]
    public async Task Receipts_are_reported_only_when_kept()
    {
        await ExecuteAsync($"DELETE FROM dbo.Files WHERE TenantId = '{_target}' AND FolderType = N'SaaSReceipts'");

        var ack = await PurgeAsync(_target, attempt: 1, _storage);

        Assert.NotNull(ack);
        Assert.Equal(new[] { TenantPurgeLegalExceptions.LegalRecords }, ack.RetainedLegalExceptions);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_taxoffix_receipt_awaiting_space_is_kept()
    {
        await ExecuteAsync($"DELETE FROM dbo.Files WHERE TenantId = '{_target}'");
        await ExecuteAsync($"UPDATE dbo.HeldFiles SET FolderType = N'SaaSReceipts' WHERE TenantId = '{_target}'");

        var ack = await PurgeAsync(_target, attempt: 1, _storage);

        Assert.Contains(TenantPurgeLegalExceptions.TaxOffixSaasReceipts, ack!.RetainedLegalExceptions);
        Assert.True(await _seeder.ExistsAsync("HeldFiles", _target));
        Assert.Empty(_storage.DeletedAllVersions);
    }

    [Fact(Timeout = 120_000)]
    public async Task Platform_tenant_is_never_purged()
    {
        var ack = await PurgeAsync(PlatformTenant.Id, attempt: 1, _storage);

        Assert.Null(ack);
        Assert.Empty(_storage.DeletedAllVersions);
        foreach (var table in _seeder.Tables)
            Assert.True(await _seeder.ExistsAsync(table, PlatformTenant.Id), table);
    }

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(
        Guid tenant,
        int attempt,
        IObjectStorage storage
    )
    {
        await using var db = TemporaryDatabase.NewContext(_connectionString, Guid.Empty);
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await CloudStorageTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenant,
                PurgedTenantId = tenant,
                PurgeRunId = _runId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-91),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new CloudStorageTenantPurgeParticipant(
                db,
                storage,
                new FakeMultipartUploadStorage(),
                Options.Create(_options)
            ),
            db,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    private HashSet<string> ExpectedPurgedTables()
    {
        using var db = TemporaryDatabase.NewContext(_connectionString, Guid.Empty);
        var withTenant = db
            .Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.FindProperty("TenantId") is not null)
            .Select(e => e.GetTableName()!);
        return withTenant.Except(Retained).Concat(PurgedWithoutTenantId).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task AssertOnlyTargetPurgedAsync(HashSet<string> purged)
    {
        foreach (var table in _seeder.Tables)
        {
            Assert.True(await _seeder.ExistsAsync(table, _other), $"{table}: the other office lost its row.");
            Assert.True(await _seeder.ExistsAsync(table, PlatformTenant.Id), $"{table}: the platform lost its row.");
            Assert.True(
                purged.Contains(table) != await _seeder.ExistsAsync(table, _target),
                $"{table}: expected purged = {purged.Contains(table)}."
            );
        }
        foreach (var table in Retained)
            Assert.True(await _seeder.ExistsAsync(table, _target), $"{table} must be kept.");

        // Recibo SaaS y archivo con retención legal: se quedan con su objeto.
        Assert.Equal(2, (await ObjectKeysAsync(_target)).Count);
        Assert.Equal(3, (await ObjectKeysAsync(_other)).Count);
    }

    private async Task CopyFileAsync(Guid tenant, string suffix, string changes)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        var columns = new List<string>();
        await using (var read = connection.CreateCommand())
        {
            read.CommandText = """
                SELECT c.name FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                 WHERE c.object_id = OBJECT_ID(N'dbo.Files') AND c.is_computed = 0 AND c.is_identity = 0
                   AND t.name NOT IN (N'timestamp', N'rowversion')
                """;
            await using var reader = await read.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                columns.Add(reader.GetString(0));
        }
        var select = columns.Select(c =>
            c switch
            {
                "Id" => "NEWID()",
                "ObjectKey" => $"[ObjectKey] + N'-{suffix}'",
                "OriginalName" => $"[OriginalName] + N'-{suffix}'",
                _ => $"[{c}]",
            }
        );
        await using var insert = connection.CreateCommand();
        insert.CommandText =
            $"INSERT INTO dbo.Files ({string.Join(", ", columns.Select(c => $"[{c}]"))}) "
            + $"SELECT {string.Join(", ", select)} FROM dbo.Files WHERE TenantId = @t AND ObjectKey NOT LIKE N'%-%';"
            + $"UPDATE dbo.Files SET {changes} WHERE TenantId = @t AND ObjectKey LIKE N'%-{suffix}'";
        insert.Parameters.AddWithValue("@t", tenant);
        await insert.ExecuteNonQueryAsync();
    }

    private async Task<List<string>> ObjectKeysAsync(Guid? tenant)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT ObjectKey FROM dbo.Files" + (tenant is null ? string.Empty : " WHERE TenantId = @t");
        if (tenant is not null)
            command.Parameters.AddWithValue("@t", tenant.Value);
        var keys = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            keys.Add(reader.GetString(0));
        return keys;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    // Almacenamiento que se cae al borrar: la purga no debe haber tocado ninguna fila.
    private sealed class FailingStorage(FakeObjectStorage inner) : IObjectStorage
    {
        public Task<PresignedUpload> CreateUploadPolicyAsync(
            string bucket,
            string objectKey,
            string contentType,
            long exactSizeBytes,
            TimeSpan lifetime,
            CancellationToken ct
        ) => inner.CreateUploadPolicyAsync(bucket, objectKey, contentType, exactSizeBytes, lifetime, ct);

        public Task<Uri> PresignGetAsync(string bucket, string objectKey, TimeSpan lifetime, CancellationToken ct) =>
            inner.PresignGetAsync(bucket, objectKey, lifetime, ct);

        public Task<Uri> PresignGetAsync(
            string bucket,
            string objectKey,
            TimeSpan lifetime,
            string contentDisposition,
            CancellationToken ct
        ) => inner.PresignGetAsync(bucket, objectKey, lifetime, contentDisposition, ct);

        public Task<long> GetSizeAsync(string bucket, string objectKey, CancellationToken ct) =>
            inner.GetSizeAsync(bucket, objectKey, ct);

        public Task<bool> ExistsAsync(string bucket, string objectKey, CancellationToken ct) =>
            inner.ExistsAsync(bucket, objectKey, ct);

        public Task DownloadAsync(string bucket, string objectKey, Stream destination, CancellationToken ct) =>
            inner.DownloadAsync(bucket, objectKey, destination, ct);

        public Task CopyAsync(string sourceBucket, string objectKey, string destinationBucket, CancellationToken ct) =>
            inner.CopyAsync(sourceBucket, objectKey, destinationBucket, ct);

        public Task CopyAsync(
            string sourceBucket,
            string sourceObjectKey,
            string destinationBucket,
            string destinationObjectKey,
            CancellationToken ct
        ) => inner.CopyAsync(sourceBucket, sourceObjectKey, destinationBucket, destinationObjectKey, ct);

        public Task DeleteAsync(string bucket, string objectKey, CancellationToken ct) =>
            throw new InvalidOperationException("Simulated storage outage.");

        public Task SetObjectTagsAsync(
            string bucket,
            string objectKey,
            IReadOnlyDictionary<string, string> tags,
            CancellationToken ct
        ) => inner.SetObjectTagsAsync(bucket, objectKey, tags, ct);

        public Task DeleteAllVersionsAsync(string bucket, string objectKey, CancellationToken ct) =>
            throw new InvalidOperationException("Simulated storage outage.");
    }
}
