extern alias BbTesting;
using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Signature.Application.Purge;
using TaxVision.Signature.Infrastructure.Purge;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>V2-F5-L11 contra SQL real: la purga borra solo la oficina pedida y un reintento no hace daño.</summary>
public sealed class SignatureTenantPurgeConsumerTests : IAsyncLifetime
{
    // Candidatas a excepción legal (evidencia ESIGN); decide el dueño.
    private static readonly string[] Retained = ["SignatureAuditEvents", "ConsentEvents"];

    // Sin TenantId: cuelgan de una solicitud, una plantilla o una entrega de la oficina.
    private static readonly string[] PurgedWithoutTenantId =
    [
        "SignedFieldValues",
        "SignatureFields",
        "SignerDocumentViews",
        "SignerDocumentCompletions",
        "SignerVerificationChallenges",
        "Signers",
        "PreparerFields",
        "SignatureCustomerFileCopies",
        "RequestDocuments",
        "TemplateFields",
        "TemplatePreparerFields",
        "TemplateSignerSlots",
        "TemplateDocuments",
        "SignatureTemplateMigrationQuarantines",
        "SignedDocumentDeliveryItems",
    ];

    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _runId = Guid.NewGuid();
    private readonly SignatureTemporaryDatabase _database = new();
    private TenantRowSeeder _seeder = null!;

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        _seeder = new TenantRowSeeder(_database.ConnectionString);
        await _seeder.SeedAsync([_target, _other, PlatformTenant.Id]);
    }

    public Task DisposeAsync() => _database.DropAsync();

    [Fact(Timeout = 120_000)]
    public async Task Deletes_only_the_target_tenant()
    {
        var expected = ExpectedPurgedTables();

        var ack = await PurgeAsync(_target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Signature", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_runId, ack.PurgeRunId);
        Assert.Equal(expected.Count, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal([TenantPurgeLegalExceptions.LegalRecords], ack.RetainedLegalExceptions);
        await AssertOnlyTargetPurgedAsync(expected);
    }

    [Fact(Timeout = 120_000)]
    public async Task Second_request_is_harmless()
    {
        var expected = ExpectedPurgedTables();
        await PurgeAsync(_target, attempt: 1);

        var retry = await PurgeAsync(_target, attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(_runId, retry.PurgeRunId);
        await AssertOnlyTargetPurgedAsync(expected);
    }

    [Fact(Timeout = 120_000)]
    public async Task Platform_tenant_is_never_purged()
    {
        var ack = await PurgeAsync(PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var table in _seeder.Tables)
            Assert.True(await _seeder.ExistsAsync(table, PlatformTenant.Id), table);
    }

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(Guid tenant, int attempt)
    {
        await using var db = _database.NewContext(Guid.Empty);
        await using var tx = await db.Database.BeginTransactionAsync();
        var ack = await SignatureTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenant,
                PurgedTenantId = tenant,
                PurgeRunId = _runId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-91),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new SignatureTenantPurgeParticipant(db),
            db,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
        await tx.CommitAsync();
        return ack;
    }

    private HashSet<string> ExpectedPurgedTables()
    {
        using var db = _database.NewContext(Guid.Empty);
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
    }
}
