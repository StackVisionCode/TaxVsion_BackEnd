using System.Reflection;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Api.Controllers;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Legal;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Tests.TestDoubles;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>
/// V2-F8-L10: el operador registra el DMCA contra la oficina dueña del archivo (ruta con el tenant objetivo, no el
/// tenant del token) y se avisa a esa oficina por un evento sin nombre de archivo.
/// </summary>
public sealed class DmcaNoticeTests
{
    [Fact]
    public async Task Records_the_file_tenant()
    {
        var officeTenant = Guid.NewGuid();
        var file = AvailableFile(officeTenant);
        var files = new FakeFileObjectRepository();
        files.Seed(file);
        var notices = new FakeDmcaNoticeRepository();
        var bus = new FakeMessageBus();
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

        var result = await RegisterDmcaTakedownHandler.Handle(
            new RegisterDmcaTakedownCommand(
                officeTenant,
                OperatorStamps.OperatorId,
                file.Id,
                "Acme Rights Holder",
                "legal@acme.example",
                "A photograph of the Golden Gate Bridge",
                "The same photograph re-uploaded without permission",
                SwornStatementAccepted: true,
                new RequestAuditContext(null, null, "corr-1"),
                Reason,
                OperatorStamps.Operator
            ),
            files,
            notices,
            new FakeStorageAuditRepository(),
            new FakeSystemClock(now),
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var notice = await notices.GetAsync(officeTenant, result.Value, CancellationToken.None);
        Assert.NotNull(notice);
        Assert.Equal(file.TenantId, notice.TenantId);

        var recorded = Assert.Single(bus.Published.OfType<DmcaNoticeRecordedIntegrationEvent>());
        Assert.Equal(officeTenant, recorded.TenantId);
        Assert.Equal(result.Value, recorded.NoticeId);
        Assert.Equal(file.Id, recorded.FileId);
        Assert.Equal(StorageCategories.Documents, recorded.Category);
        Assert.Equal(now, recorded.RecordedAtUtc);
        Assert.Equal(Reason, OperatorStamps.SingleAudit(bus.Published).Reason);
    }

    [Fact]
    public async Task Register_without_reason_is_rejected_before_blocking()
    {
        var officeTenant = Guid.NewGuid();
        var file = AvailableFile(officeTenant);
        var files = new FakeFileObjectRepository();
        files.Seed(file);
        var notices = new FakeDmcaNoticeRepository();
        var bus = new FakeMessageBus();

        var result = await RegisterDmcaTakedownHandler.Handle(
            new RegisterDmcaTakedownCommand(
                officeTenant,
                OperatorStamps.OperatorId,
                file.Id,
                "Acme Rights Holder",
                "legal@acme.example",
                "A photograph of the Golden Gate Bridge",
                "The same photograph re-uploaded without permission",
                SwornStatementAccepted: true,
                new RequestAuditContext(null, null, "corr-1"),
                "short",
                OperatorStamps.Operator
            ),
            files,
            notices,
            new FakeStorageAuditRepository(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        Assert.Equal(PlatformReason.Invalid, result.Error);
        Assert.Equal(FileStatus.Available, file.Status);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Reinstate_requires_a_reason_and_audits_it()
    {
        var officeTenant = Guid.NewGuid();
        var file = AvailableFile(officeTenant);
        file.BlockForTakedown(DateTime.UtcNow);
        file.PlaceLegalHold();
        var files = new FakeFileObjectRepository();
        files.Seed(file);
        var notices = new FakeDmcaNoticeRepository();
        var notice = DmcaNotice
            .Register(
                Guid.NewGuid(),
                officeTenant,
                file.Id,
                "Acme Rights Holder",
                ClaimantEmail.Create("legal@acme.example").Value,
                "A photograph",
                "The same photograph",
                true,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        notices.Seed(notice);

        ReinstateDmcaFileCommand Command(string? reason) =>
            new(
                officeTenant,
                OperatorStamps.OperatorId,
                notice.Id,
                null,
                new RequestAuditContext(null, null, "corr-2"),
                reason,
                OperatorStamps.Operator
            );

        var bus = new FakeMessageBus();
        var refused = await Reinstate(Command(null));
        Assert.Equal(PlatformReason.Invalid, refused.Error);
        Assert.Equal(DmcaNoticeStatus.Received, notice.Status);

        var done = await Reinstate(Command(Reason));
        Assert.True(done.IsSuccess);
        Assert.Equal(DmcaNoticeStatus.Reinstated, notice.Status);
        Assert.Equal(Reason, notice.ResolutionNotes);
        Assert.Equal(Reason, OperatorStamps.SingleAudit(bus.Published).Reason);

        Task<BuildingBlocks.Results.Result> Reinstate(ReinstateDmcaFileCommand command) =>
            ReinstateDmcaFileHandler.Handle(
                command,
                notices,
                files,
                new FakeStorageAuditRepository(),
                new FakeSystemClock(DateTime.UtcNow),
                new FakeUnitOfWork(),
                bus,
                CancellationToken.None
            );
    }

    private const string Reason = "Valid notice received by the legal team";

    [Fact]
    public void Recorded_event_has_no_file_name_or_claimant()
    {
        var names = typeof(DmcaNoticeRecordedIntegrationEvent).GetProperties().Select(p => p.Name).ToList();

        Assert.DoesNotContain(names, name => name.Contains("Name", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name.Contains("Claimant", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name.Contains("Key", StringComparison.Ordinal));
    }

    [Fact]
    public void Register_and_reinstate_take_the_target_tenant_from_the_route()
    {
        var route = typeof(DmcaAdminController).GetCustomAttribute<RouteAttribute>();
        Assert.Equal("storage/admin/tenants/{tenantId:guid}/dmca-notices", route?.Template);

        foreach (
            var action in new[] { nameof(DmcaAdminController.RegisterTakedown), nameof(DmcaAdminController.Reinstate) }
        )
        {
            var method = typeof(DmcaAdminController).GetMethod(action)!;
            Assert.Contains(method.GetParameters(), p => p.Name == "tenantId" && p.ParameterType == typeof(Guid));
        }

        // El registro ya no vive en la ruta de oficina, que tomaba el tenant del token.
        Assert.Null(typeof(LegalController).GetMethod("RegisterTakedown"));
        Assert.Null(typeof(LegalController).GetMethod("Reinstate"));
    }

    private static FileObject AvailableFile(Guid tenantId)
    {
        var key = ObjectKey.Create($"tenants/{tenantId:N}/tenant/documents/2025/{Guid.NewGuid():N}.pdf").Value;
        var file = FileObject
            .Register(
                Guid.NewGuid(),
                tenantId,
                OwnerType.Tenant,
                null,
                FolderType.Documents,
                2025,
                key,
                "return.pdf",
                "application/pdf",
                10,
                Guid.NewGuid(),
                DateTime.UtcNow,
                DateTime.UtcNow.AddHours(24)
            )
            .Value;
        file.MarkPendingScan(DateTime.UtcNow);
        file.MarkScanning();
        file.MarkAvailable(ChecksumSha256.Create(new string('a', 64)).Value, "application/pdf", DateTime.UtcNow);
        return file;
    }
}
