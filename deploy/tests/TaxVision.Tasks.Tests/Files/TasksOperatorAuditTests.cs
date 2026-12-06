using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Tasks.Application.Files;
using TaxVision.Tasks.Application.Platform;
using TaxVision.Tasks.Tests.Dependencies;
using TaxVision.Tasks.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Tasks.Tests.Files;

/// <summary>V2-F2-L10: la reposición de Tasks deja un registro durable con motivo, oficina y conteos.</summary>
public sealed class TasksOperatorAuditTests
{
    private const string Reason = "Backfill after the storage migration";
    private static readonly Guid Tenant = Guid.Parse("5a7d9c1e-2b3f-4a6d-8e9f-0a1b2c3d4e5f");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redeclare_records_reason_tenant_dry_run_and_counts(bool dryRun)
    {
        var bus = new FakeMessageBus();

        var result = await RedeclareAsync(bus, dryRun, Reason, OperatorStamps.Operator);

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(TasksOperatorAudit.FileSourcesRedeclared, record.Action);
        Assert.Equal(TasksOperatorAudit.RepairResource, record.ResourceType);
        Assert.Equal(Tenant.ToString(), record.ResourceId);
        Assert.Equal(Tenant, record.TargetTenantId);
        Assert.Equal(Reason, record.Reason);
        Assert.Equal(OperatorStamps.OperatorId, record.OperatorUserId);
        Assert.Equal(
            $"{{\"dryRun\":{(dryRun ? "true" : "false")},\"resourcesScanned\":2,\"filesDeclared\":3}}",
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

    private static Task<BuildingBlocks.Results.Result<RedeclareFileSourcesReport>> RedeclareAsync(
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

    private sealed class CountingRedeclarer : IFileSourceRedeclarer
    {
        public Task<RedeclareFileSourcesReport> RedeclareAsync(Guid tenantId, bool dryRun, CancellationToken ct) =>
            Task.FromResult(new RedeclareFileSourcesReport(dryRun, 2, 3));

        public Task<IReadOnlyList<FileSourceDeclaredIntegrationEvent>> DeclarationsForAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> fileIds,
            string correlationId,
            CancellationToken ct
        ) => throw new NotSupportedException();
    }
}
