extern alias BbTesting;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Web.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Tasks.Application.Purge;
using TaxVision.Tasks.Infrastructure.Purge;

namespace TaxVision.Tasks.Tests.ClientForms.Integration;

/// <summary>
/// PB-07 contra SQL real: el borrado de un cliente quita sus formularios y pedidos, deja sus tareas y consentimientos
/// sin datos personales y no toca al otro cliente de la oficina ni a la otra oficina.
/// </summary>
public sealed class TasksCustomerErasureConsumerTests : IAsyncLifetime
{
    // Tablas con el vínculo al cliente que se siembra a mano (el sembrador deja los nullables vacíos).
    private static readonly (string Table, string Column)[] CustomerColumns =
    [
        ("Tasks", "CustomerId"),
        ("ClientRequests", "CustomerId"),
        ("FormRequests", "CustomerId"),
        ("FormParticipants", "LinkedCustomerId"),
        ("FormConsentRecords", "CustomerId"),
        ("FormAnswerIndexEntries", "CustomerId"),
        ("CustomerDirectoryEntries", "CustomerId"),
        ("CustomerAssignmentProjections", "CustomerId"),
    ];

    // Lo que el borrado toca: el grafo del otro cliente se mueve a la misma oficina.
    private static readonly string[] MovedToSameOffice =
    [
        "Tasks",
        "TaskAttachments",
        "ClientRequests",
        "FormRequests",
        "FormAttachments",
        "FormAnswerIndexEntries",
        "FormAccessGrants",
        "FormAccessSessions",
        "FormAccessChallenges",
        "FormActionRuns",
        "FormConsentRecords",
        "FormParticipants",
        "CustomerDirectoryEntries",
        "CustomerAssignmentProjections",
    ];

    private static readonly string[] Deleted =
    [
        "TaskAttachments",
        "ClientRequests",
        "ClientRequestDocuments",
        "FormSubmissions",
        "FormSubmissionRevisions",
        "FormFieldComments",
        "FormSensitiveAnswers",
        "FormAttachments",
        "FormAnswerIndexEntries",
        "FormAccessGrants",
        "FormAccessSessions",
        "FormAccessChallenges",
        "FormActionRuns",
        "CustomerDirectoryEntries",
        "CustomerAssignmentProjections",
    ];

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _otherTenant = Guid.NewGuid();
    private readonly Guid _sameOffice = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _otherCustomer = Guid.NewGuid();
    private readonly TasksTemporaryDatabase _database = new();
    private TenantRowSeeder _seeder = null!;

    public async Task InitializeAsync()
    {
        await using (var db = _database.NewContext(Guid.Empty))
            await db.Database.MigrateAsync();
        _seeder = new TenantRowSeeder(_database.ConnectionString);
        await _seeder.SeedAsync([_tenant, _otherTenant, _sameOffice]);

        foreach (var (table, column) in CustomerColumns)
        {
            await ExecuteAsync($"UPDATE dbo.[{table}] SET [{column}] = @c WHERE TenantId IN (@t, @o)", _customer);
            await ExecuteAsync($"UPDATE dbo.[{table}] SET [{column}] = @c WHERE TenantId = @s", _otherCustomer);
        }
        await ExecuteAsync("UPDATE dbo.FormRequests SET MessageToClient = N'Hi Jane' WHERE 1 = 1", _customer);
        await ExecuteAsync("UPDATE dbo.FormParticipants SET FullName = N'Jane Doe' WHERE 1 = 1", _customer);
        await ExecuteAsync("UPDATE dbo.FormConsentRecords SET ClientIp = N'10.0.0.1' WHERE 1 = 1", _customer);
        foreach (var table in MovedToSameOffice)
            await ExecuteAsync($"UPDATE dbo.[{table}] SET TenantId = @t WHERE TenantId = @s", _customer);
    }

    public Task DisposeAsync() => _database.DropAsync();

    [Fact(Timeout = 120_000)]
    public async Task Erasure_removes_the_customer_and_keeps_the_others()
    {
        var ack = await EraseAsync(attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Tasks", ack.Service);
        Assert.Equal(_customer, ack.CustomerId);
        Assert.Equal([TasksCustomerErasureParticipant.RetainedConsentRecords], ack.Retained);

        foreach (var table in _seeder.Tables)
        {
            Assert.True(await _seeder.ExistsAsync(table, _otherTenant), $"{table}: the other office lost its row.");
            Assert.True(await _seeder.ExistsAsync(table, _sameOffice), $"{table}: the other customer lost its row.");
            Assert.Equal(!Deleted.Contains(table), await _seeder.ExistsAsync(table, _tenant));
        }

        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM dbo.Tasks WHERE TenantId = @t AND CustomerId = @c"));
        // De las asignaciones queda solo la marca de borrado (usuario vacío).
        Assert.Equal(
            0,
            await CountAsync(
                "SELECT COUNT(*) FROM dbo.CustomerAssignmentProjections WHERE TenantId = @t AND CustomerId = @c AND UserId <> '00000000-0000-0000-0000-000000000000'"
            )
        );
        Assert.Equal(
            1,
            await CountAsync(
                $"SELECT COUNT(*) FROM dbo.Tasks WHERE TenantId = @t AND CustomerId IS NULL AND Title = N'{TasksCustomerErasureParticipant.NeutralTitle}'"
            )
        );
        Assert.Equal(
            0,
            await CountAsync(
                "SELECT COUNT(*) FROM dbo.FormRequests WHERE CustomerId = @c AND TenantId = @t AND MessageToClient IS NOT NULL"
            )
        );
        Assert.Equal(
            0,
            await CountAsync(
                "SELECT COUNT(*) FROM dbo.FormParticipants WHERE LinkedCustomerId = @c AND TenantId = @t AND FullName IS NOT NULL"
            )
        );
        Assert.Equal(
            0,
            await CountAsync(
                "SELECT COUNT(*) FROM dbo.FormConsentRecords WHERE CustomerId = @c AND TenantId = @t AND ClientIp <> N''"
            )
        );
        Assert.Equal(
            1,
            await CountAsync(
                "SELECT COUNT(*) FROM dbo.FormRequests WHERE CustomerId = @o AND MessageToClient = N'Hi Jane'"
            )
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task Task_history_no_longer_names_the_customer()
    {
        const string Own = "(SELECT TOP 1 Id FROM dbo.Tasks WHERE TenantId = @t AND CustomerId = @c)";
        const string Other = "(SELECT TOP 1 Id FROM dbo.Tasks WHERE TenantId = @t AND CustomerId <> @c)";
        const string Insert =
            "INSERT INTO dbo.TaskActivities (Id, TenantId, TaskId, Kind, ActorUserId, OccurredAtUtc, DataJson) ";
        await ExecuteAsync(
            Insert
                + $"SELECT NEWID(), @t, {Own}, N'Cancelled', NULL, SYSUTCDATETIME(), N'{{\"reason\":\"Jane Doe moved away\"}}'",
            _customer
        );
        await ExecuteAsync(
            Insert
                + $"SELECT NEWID(), @t, {Other}, N'DependencyAdded', NULL, SYSUTCDATETIME(), "
                + $"N'{{\"dependsOnTaskId\":\"' + LOWER(CONVERT(nvarchar(36), {Own})) + N'\",\"title\":\"Jane Doe 1040\"}}'",
            _customer
        );
        await ExecuteAsync(
            Insert
                + $"SELECT NEWID(), @t, {Other}, N'ReferenceChanged', NULL, SYSUTCDATETIME(), "
                + "N'{\"previousCustomerId\":\"' + LOWER(CONVERT(nvarchar(36), @c)) + N'\",\"taxYear\":\"2025\"}'",
            _customer
        );
        await ExecuteAsync(
            Insert
                + $"SELECT NEWID(), @t, {Other}, N'Cancelled', NULL, SYSUTCDATETIME(), N'{{\"reason\":\"Keep me\"}}'",
            _customer
        );

        var ack = await EraseAsync(attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM dbo.TaskActivities WHERE DataJson LIKE N'%Jane%'"));
        Assert.Equal(
            0,
            await CountAsync(
                "SELECT COUNT(*) FROM dbo.TaskActivities WHERE DataJson LIKE N'%' + LOWER(CONVERT(nvarchar(36), @c)) + N'%'"
            )
        );
        Assert.Equal(
            1,
            await CountAsync("SELECT COUNT(*) FROM dbo.TaskActivities WHERE DataJson LIKE N'%dependsOnTaskId%'")
        );
        Assert.Equal(
            1,
            await CountAsync("SELECT COUNT(*) FROM dbo.TaskActivities WHERE DataJson = N'{\"taxYear\":\"2025\"}'")
        );
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM dbo.TaskActivities WHERE DataJson LIKE N'%Keep me%'"));
    }

    [Fact(Timeout = 120_000)]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await EraseAsync(attempt: 1);

        await using (var db = _database.NewContext(Guid.Empty))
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

        await using var check = _database.NewContext(Guid.Empty);
        Assert.False(
            await check
                .Set<CustomerAssignmentProjection>()
                .IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenant && a.CustomerId == _customer && a.UserId != Guid.Empty)
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_changes_nothing_and_acknowledges_again()
    {
        await EraseAsync(attempt: 1);

        var retry = await EraseAsync(attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(0, retry.AnonymizedRecords);
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> EraseAsync(int attempt)
    {
        await using var db = _database.NewContext(Guid.Empty);
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await TasksCustomerErasureConsumer.Handle(
            new CustomerErasureRequestedIntegrationEvent
            {
                TenantId = _tenant,
                CustomerId = _customer,
                ErasureId = Guid.NewGuid(),
                RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTime.UtcNow,
                Attempt = attempt,
            },
            new TasksCustomerErasureParticipant(db),
            db,
            NullLogger<CustomerErasureRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    private async Task ExecuteAsync(string sql, Guid customer)
    {
        await using var connection = new SqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@c", customer);
        command.Parameters.AddWithValue("@t", _tenant);
        command.Parameters.AddWithValue("@o", _otherTenant);
        command.Parameters.AddWithValue("@s", _sameOffice);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<int> CountAsync(string sql)
    {
        await using var connection = new SqlConnection(_database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@c", _customer);
        command.Parameters.AddWithValue("@t", _tenant);
        command.Parameters.AddWithValue("@o", _otherCustomer);
        return (int)(await command.ExecuteScalarAsync())!;
    }
}
