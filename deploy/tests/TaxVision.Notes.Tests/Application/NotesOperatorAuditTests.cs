using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notes.Application.Notes.Abstractions;
using TaxVision.Notes.Application.Notes.Commands;
using TaxVision.Notes.Application.Platform;
using TaxVision.Notes.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Notes.Tests.Application;

/// <summary>V2-F2-L10: la reposición de Notes deja un registro durable con motivo, oficina y conteos.</summary>
public sealed class NotesOperatorAuditTests
{
    private const string Reason = "Backfill after the storage migration";
    private static readonly Guid Tenant = Guid.Parse("6b8e0d2f-3c4a-4b7e-9f0a-1b2c3d4e5f60");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redeclare_records_reason_tenant_dry_run_and_counts(bool dryRun)
    {
        var bus = new FakeMessageBus();

        var result = await RedeclareAsync(bus, dryRun, Reason, OperatorStamps.Operator);

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(NotesOperatorAudit.FileSourcesRedeclared, record.Action);
        Assert.Equal(NotesOperatorAudit.RepairResource, record.ResourceType);
        Assert.Equal(Tenant.ToString(), record.ResourceId);
        Assert.Equal(Tenant, record.TargetTenantId);
        Assert.Equal(Reason, record.Reason);
        Assert.Equal(OperatorStamps.OperatorId, record.OperatorUserId);
        Assert.Equal(
            $"{{\"dryRun\":{(dryRun ? "true" : "false")},\"resourcesScanned\":4,\"filesDeclared\":5}}",
            record.AfterJson
        );
    }

    [Fact]
    public async Task Invalid_reason_leaves_no_record()
    {
        var bus = new FakeMessageBus();

        var result = await RedeclareAsync(bus, false, "short", OperatorStamps.Operator);

        Assert.True(result.IsFailure);
        OperatorStamps.NoAudit(bus.Published);
    }

    [Fact]
    public async Task Without_stamp_there_is_no_record()
    {
        var bus = new FakeMessageBus();

        var result = await RedeclareAsync(bus, false, Reason, stamp: null);

        Assert.True(result.IsSuccess);
        OperatorStamps.NoAudit(bus.Published);
    }

    private static Task<Result<RedeclareFileSourcesReport>> RedeclareAsync(
        FakeMessageBus bus,
        bool dryRun,
        string reason,
        PlatformOperatorStamp? stamp
    ) =>
        RedeclareFileSourcesHandler.Handle(
            new RedeclareFileSourcesCommand(Tenant, dryRun, reason, stamp),
            new CountingRedeclarer(),
            bus,
            NullLogger<RedeclareFileSourcesCommand>.Instance,
            CancellationToken.None
        );

    private sealed class CountingRedeclarer : INoteFileSourceRedeclarer
    {
        public Task<RedeclareFileSourcesReport> RedeclareAsync(Guid tenantId, bool dryRun, CancellationToken ct) =>
            Task.FromResult(new RedeclareFileSourcesReport(dryRun, 4, 5));

        public Task<IReadOnlyList<FileSourceDeclaredIntegrationEvent>> DeclarationsForAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> fileIds,
            string correlationId,
            CancellationToken ct
        ) => throw new NotSupportedException();
    }
}
