using System.Net;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Web.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Api.Controllers;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Moderation;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Tests.Application;
using TaxVision.CloudStorage.Tests.Domain;
using TaxVision.CloudStorage.Tests.TestDoubles;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>
/// V2-F2-L08: lo que el operador hace en la moderación queda en la auditoría de plataforma; la vista previa es una
/// lectura sensible y avisa a la oficina dueña del archivo (DV2-16).
/// </summary>
public sealed class ContentModerationAdminControllerTests
{
    private readonly CloudStorageOptions _options = new();
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeStorageLimitRepository _limits = new();
    private readonly FakeObjectStorage _storage = new();
    private readonly FakeStorageAuditRepository _audit = new();
    private readonly FakeMessageBus _bus = new();

    public ContentModerationAdminControllerTests() =>
        _bus.OnInvokeWithResult = async message =>
            message switch
            {
                PreviewContentReviewFileCommand preview => await PreviewContentReviewFileHandler.Handle(
                    preview,
                    _files,
                    _storage,
                    _audit,
                    Options.Create(_options),
                    new FakeStoragePlatformSettingsProvider(),
                    new FakeSystemClock(DateTime.UtcNow),
                    new FakeUnitOfWork(),
                    _bus,
                    CancellationToken.None
                ),
                ApproveContentReviewCommand approve => await ApproveContentReviewHandler.Handle(
                    approve,
                    _files,
                    _limits,
                    _storage,
                    _audit,
                    Options.Create(_options),
                    new FakeSystemClock(DateTime.UtcNow),
                    new FakeUnitOfWork(),
                    _bus,
                    CancellationToken.None
                ),
                _ => throw new InvalidOperationException(message.GetType().Name),
            };

    private FileObject SeedPendingReview()
    {
        var file = FileObjectReviewTransitionTests.PendingReview();
        _files.Seed(file);
        _limits.Seed(TenantStorageLimit.Create(file.TenantId, "starter", 1_000, 1_000));
        _storage.Existing.Add((_options.QuarantineBucket, file.ObjectKey));
        return file;
    }

    [Fact]
    public async Task Preview_records_sensitive_read_and_notifies_office()
    {
        var file = SeedPendingReview();

        var result = await Controller().Preview(file.TenantId, file.Id, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        var record = OperatorStamps.SingleAudit(_bus.Published);
        Assert.True(record.IsSensitiveRead);
        Assert.Equal(file.TenantId, record.TargetTenantId);
        Assert.Equal(file.Id.ToString(), record.ResourceId);
        Assert.Equal(CloudStorageOperatorAudit.FileResource, record.ResourceType);
        Assert.Equal(CloudStorageOperatorAudit.ModerationPreviewed, record.Action);
        Assert.Equal(OperatorStamps.OperatorId, record.OperatorUserId);
        var notice = Assert.Single(_bus.Published.OfType<ModerationPreviewAccessedIntegrationEvent>());
        Assert.Equal(file.TenantId, notice.TenantId);
        Assert.Equal(file.Id, notice.FileId);
        Assert.Contains(_audit.Logs, log => log.Action == "moderation.preview");

        // Un archivo fuera de moderación no deja registro ni aviso.
        _bus.Published.Clear();
        var available = SeedPendingReview();
        Assert.True(available.ApproveReview(DateTime.UtcNow, "corr").IsSuccess);
        Assert.Equal(FileStatus.Available, available.Status);

        var refused = await Controller().Preview(available.TenantId, available.Id, CancellationToken.None);

        Assert.IsNotType<OkObjectResult>(refused);
        OperatorStamps.NoAudit(_bus.Published);
        Assert.Empty(_bus.Published.OfType<ModerationPreviewAccessedIntegrationEvent>());
    }

    [Fact]
    public async Task Every_preview_notifies_the_office_without_deduplication()
    {
        var file = SeedPendingReview();

        await Controller().Preview(file.TenantId, file.Id, CancellationToken.None);
        await Controller().Preview(file.TenantId, file.Id, CancellationToken.None);

        Assert.Equal(2, _bus.Published.OfType<ModerationPreviewAccessedIntegrationEvent>().Count());
        Assert.Equal(2, _bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>().Count());
    }

    [Fact]
    public async Task Preview_without_audit_still_notifies_the_office()
    {
        var file = SeedPendingReview();

        await Controller(auditEnabled: false).Preview(file.TenantId, file.Id, CancellationToken.None);

        OperatorStamps.NoAudit(_bus.Published);
        Assert.Single(_bus.Published.OfType<ModerationPreviewAccessedIntegrationEvent>());
    }

    [Fact]
    public async Task Approving_records_one_operator_action_for_the_office()
    {
        var file = SeedPendingReview();

        var result = await Controller().Approve(file.TenantId, file.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        var record = OperatorStamps.SingleAudit(_bus.Published);
        Assert.Equal(CloudStorageOperatorAudit.ModerationApproved, record.Action);
        Assert.Equal(file.TenantId, record.TargetTenantId);
        Assert.Equal(file.Id.ToString(), record.ResourceId);
        Assert.False(record.IsSensitiveRead);
    }

    [Fact]
    public async Task Approving_with_audit_off_records_nothing()
    {
        var file = SeedPendingReview();

        await Controller(auditEnabled: false).Approve(file.TenantId, file.Id, CancellationToken.None);

        OperatorStamps.NoAudit(_bus.Published);
    }

    private ContentModerationAdminController Controller(bool auditEnabled = true)
    {
        var correlation = new CorrelationContext();
        correlation.Set("trace-moderation");
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim("sub", OperatorStamps.OperatorId.ToString()),
                        new Claim(ClaimNames.ActorType, nameof(ActorType.PlatformAdmin)),
                    ],
                    "test"
                )
            ),
            RequestServices = new ServiceCollection()
                .AddSingleton<ICorrelationContext>(correlation)
                .AddSingleton(Options.Create(new PlatformAuditOptions { Enabled = auditEnabled }))
                .BuildServiceProvider(),
        };
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        return new ContentModerationAdminController(_bus, correlation)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
        };
    }
}
