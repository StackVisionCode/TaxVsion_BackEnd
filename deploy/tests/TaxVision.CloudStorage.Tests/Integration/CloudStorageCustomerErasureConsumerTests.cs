extern alias BbTesting;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Purge;
using TaxVision.CloudStorage.Infrastructure.Purge;
using TaxVision.CloudStorage.Tests.Application;

namespace TaxVision.CloudStorage.Tests.Integration;

/// <summary>
/// PB-07 contra SQL real y almacenamiento falso: "Delete client" borra los archivos, carpetas, enlaces y reglas del
/// cliente pedido (objetos incluidos), conserva lo que está en legal hold y no toca a otro cliente ni a otra oficina.
/// </summary>
public sealed class CloudStorageCustomerErasureConsumerTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _anotherCustomer = Guid.NewGuid();
    private readonly Guid _erasureId = Guid.NewGuid();
    private readonly Guid _ownFile = Guid.NewGuid();
    private readonly Guid _customerFolder = Guid.NewGuid();
    private readonly string _connectionString = TemporaryDatabase.ConnectionStringFor(
        $"cst_erase_{Guid.NewGuid():N}"[..22]
    );
    private readonly CloudStorageOptions _options = new();
    private readonly FakeObjectStorage _storage = new();
    private readonly HashSet<Guid> _copies = [];

    public async Task InitializeAsync()
    {
        await using (var db = TemporaryDatabase.NewContext(_connectionString, Guid.Empty))
            await db.Database.MigrateAsync();
        await new TenantRowSeeder(_connectionString).SeedAsync([_tenant, _other]);
        await ExecuteAsync(
            """
            UPDATE dbo.Files SET FolderType = N'Documents', OwnerType = N'Tenant', OwnerId = NULL,
                RelatedCustomerId = NULL, Status = N'Available', StatusBeforeSoftDelete = NULL, IsLegalHeld = 0,
                LegalHoldOrigin = NULL, MultipartUploadId = NULL, ScanReport = NULL;
            UPDATE dbo.Folders SET OwnerType = N'Tenant', OwnerId = NULL;
            """
        );

        var c = $"'{_customer}'";
        await CopyFileAsync(_tenant, "own", _ownFile, $"OwnerType = N'Customer', OwnerId = {c}");
        await CopyFileAsync(_tenant, "related", Guid.NewGuid(), $"RelatedCustomerId = {c}");
        await CopyFileAsync(
            _tenant,
            "held",
            Guid.NewGuid(),
            $"OwnerType = N'Customer', OwnerId = {c}, IsLegalHeld = 1"
        );
        await CopyFileAsync(
            _tenant,
            "another",
            Guid.NewGuid(),
            $"OwnerType = N'Customer', OwnerId = '{_anotherCustomer}'"
        );
        await CopyFileAsync(_other, "own", Guid.NewGuid(), $"OwnerType = N'Customer', OwnerId = {c}");

        await CopyRowAsync(
            "Folders",
            _tenant,
            _customerFolder,
            new Dictionary<string, string>
            {
                ["Name"] = "[Name] + N'-customer'",
                ["RelativePath"] = "[RelativePath] + N'-customer'",
                ["ParentFolderId"] = "NULL",
                ["Category"] = "NULL",
                ["OwnerType"] = "N'Customer'",
                ["OwnerId"] = c,
            }
        );
        await ExecuteAsync($"UPDATE dbo.ShareLinks SET ResourceId = '{_ownFile}' WHERE TenantId = '{_tenant}'");
        await ExecuteAsync($"UPDATE dbo.StorageAccessLogs SET FileId = '{_ownFile}' WHERE TenantId = '{_tenant}'");
        await ExecuteAsync(
            $"""
            UPDATE dbo.HeldFiles SET OwnerType = N'Customer', OwnerId = {c}, FolderType = N'Documents';
            UPDATE dbo.CustomerDocumentAccessRules SET CustomerId = {c};
            UPDATE dbo.CustomerAccessRuleAudits SET CustomerId = {c};
            UPDATE dbo.CustomerAssignmentProjections SET CustomerId = {c};
            """
        );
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
    public async Task Deletes_the_customer_files_and_keeps_legal_holds()
    {
        var ack = await EraseAsync(_tenant, _customer, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("CloudStorage", ack.Service);
        Assert.Equal(_erasureId, ack.ErasureId);
        Assert.Equal(_customer, ack.CustomerId);
        Assert.Contains("LegalHold", ack.Retained);
        // Propio, relacionado y el que esperaba espacio.
        Assert.Equal(3, ack.DeletedFiles);

        var keys = await ObjectKeysAsync(_tenant);
        Assert.DoesNotContain(keys, k => k.EndsWith("-own") || k.EndsWith("-related"));
        Assert.Contains(keys, k => k.EndsWith("-held"));
        Assert.Contains(keys, k => k.EndsWith("-another"));
        Assert.Equal(3, keys.Count);
        Assert.Contains(_storage.DeletedAllVersions, d => d.ObjectKey.EndsWith("-own"));
        Assert.Contains(_storage.DeletedAllVersions, d => d.ObjectKey.EndsWith("-related"));
        Assert.Contains(_storage.DeletedAllVersions, d => d.Bucket == _options.HeldBucket);
        Assert.DoesNotContain(_storage.DeletedAllVersions, d => d.ObjectKey.EndsWith("-held"));

        Assert.Equal(0, await CountAsync("Folders", _tenant, $"Id = '{_customerFolder}'"));
        Assert.Equal(0, await CountAsync("ShareLinks", _tenant));
        Assert.Equal(0, await CountAsync("StorageAccessLogs", _tenant));
        Assert.Equal(0, await CountAsync("HeldFiles", _tenant));
        Assert.Equal(0, await CountAsync("CustomerDocumentAccessRules", _tenant));
        Assert.Equal(0, await CountAsync("CustomerAccessRuleAudits", _tenant));
        Assert.Equal(0, await CountAsync("CustomerAssignmentProjections", _tenant, RealAssignment));

        // La otra oficina no pierde nada, aunque el id del cliente coincida.
        Assert.Equal(2, (await ObjectKeysAsync(_other)).Count);
        foreach (
            var table in new[]
            {
                "ShareLinks",
                "StorageAccessLogs",
                "HeldFiles",
                "CustomerDocumentAccessRules",
                "CustomerAccessRuleAudits",
                "CustomerAssignmentProjections",
            }
        )
            Assert.Equal(1, await CountAsync(table, _other));
    }

    [Fact(Timeout = 120_000)]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await EraseAsync(_tenant, _customer, attempt: 1);

        await using (var db = TemporaryDatabase.NewContext(_connectionString, Guid.Empty))
            await CustomerAssignmentsProjectionConsumer.Handle(
                new CustomerAssignmentsChangedIntegrationEvent
                {
                    TenantId = _tenant,
                    CustomerId = _customer,
                    AssigneeUserIds = [Guid.NewGuid()],
                    Version = DateTime.UtcNow.AddDays(1),
                },
                new CustomerAssignmentProjectionStore(db),
                db,
                new CorrelationContext(),
                CancellationToken.None
            );

        Assert.Equal(0, await CountAsync("CustomerAssignmentProjections", _tenant, RealAssignment));
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_is_harmless()
    {
        await EraseAsync(_tenant, _customer, attempt: 1);
        var deletedBefore = _storage.DeletedAllVersions.Count;

        var retry = await EraseAsync(_tenant, _customer, attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(0, retry.DeletedFiles);
        Assert.Contains("LegalHold", retry.Retained);
        Assert.Equal(deletedBefore, _storage.DeletedAllVersions.Count);
        Assert.Equal(3, (await ObjectKeysAsync(_tenant)).Count);
    }

    [Fact(Timeout = 120_000)]
    public async Task Platform_tenant_or_empty_customer_erase_nothing()
    {
        Assert.Null(await EraseAsync(PlatformTenant.Id, _customer, attempt: 1));
        Assert.Null(await EraseAsync(_tenant, Guid.Empty, attempt: 1));
        Assert.Empty(_storage.DeletedAllVersions);
        Assert.Equal(5, (await ObjectKeysAsync(_tenant)).Count);
    }

    [Fact(Timeout = 120_000)]
    public async Task Holds_count_only_the_customer_files_under_legal_hold_in_the_office()
    {
        await using var db = TemporaryDatabase.NewContext(_connectionString, Guid.Empty);
        var reader = new CustomerErasureHoldsReader(db);

        Assert.Equal(1, await reader.CountLegalHeldFilesAsync(_tenant, _customer, CancellationToken.None));
        Assert.Equal(0, await reader.CountLegalHeldFilesAsync(_tenant, _anotherCustomer, CancellationToken.None));
        Assert.Equal(0, await reader.CountLegalHeldFilesAsync(_other, _customer, CancellationToken.None));
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> EraseAsync(
        Guid tenant,
        Guid customer,
        int attempt
    )
    {
        await using var db = TemporaryDatabase.NewContext(_connectionString, Guid.Empty);
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await CloudStorageCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = tenant,
                CustomerId = customer,
                ErasureId = _erasureId,
                RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTime.UtcNow,
                Attempt = attempt,
            },
            new CloudStorageCustomerErasureParticipant(
                db,
                _storage,
                new FakeMultipartUploadStorage(),
                Options.Create(_options)
            ),
            db,
            NullLogger<CustomerErasureRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    private Task CopyFileAsync(Guid tenant, string suffix, Guid id, string changes) =>
        CopyRowAsync(
            "Files",
            tenant,
            id,
            new Dictionary<string, string>
            {
                ["ObjectKey"] = $"[ObjectKey] + N'-{suffix}'",
                ["OriginalName"] = $"[OriginalName] + N'-{suffix}'",
            },
            changes
        );

    // Copia la fila sembrada de la oficina con un Id nuevo y aplica los cambios.
    private async Task CopyRowAsync(
        string table,
        Guid tenant,
        Guid id,
        IReadOnlyDictionary<string, string> overrides,
        string? changes = null
    )
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        var columns = new List<string>();
        await using (var read = connection.CreateCommand())
        {
            read.CommandText = """
                SELECT c.name FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                 WHERE c.object_id = OBJECT_ID(@table) AND c.is_computed = 0 AND c.is_identity = 0
                   AND t.name NOT IN (N'timestamp', N'rowversion')
                """;
            read.Parameters.AddWithValue("@table", $"dbo.{table}");
            await using var reader = await read.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                columns.Add(reader.GetString(0));
        }
        var select = columns.Select(col =>
            col == "Id" ? $"'{id}'"
            : overrides.TryGetValue(col, out var expression) ? expression
            : $"[{col}]"
        );
        await using var insert = connection.CreateCommand();
        insert.CommandText =
            $"INSERT INTO dbo.{table} ({string.Join(", ", columns.Select(col => $"[{col}]"))}) "
            + $"SELECT {string.Join(", ", select)} FROM dbo.{table} WHERE TenantId = @t{NotCopied()};"
            + (changes is null ? string.Empty : $"UPDATE dbo.{table} SET {changes} WHERE Id = '{id}'");
        insert.Parameters.AddWithValue("@t", tenant);
        await insert.ExecuteNonQueryAsync();
        _copies.Add(id);
    }

    // Solo la fila sembrada, no las copias ya hechas.
    private string NotCopied() =>
        _copies.Count == 0 ? string.Empty : $" AND Id NOT IN ({string.Join(", ", _copies.Select(x => $"'{x}'"))})";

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

    // Excluye la marca de borrado (fila sin usuario).
    private const string RealAssignment = "UserId <> '00000000-0000-0000-0000-000000000000'";

    private async Task<int> CountAsync(string table, Guid tenant, string? where = null)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT COUNT(*) FROM dbo.{table} WHERE TenantId = @t" + (where is null ? string.Empty : $" AND {where}");
        command.Parameters.AddWithValue("@t", tenant);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
