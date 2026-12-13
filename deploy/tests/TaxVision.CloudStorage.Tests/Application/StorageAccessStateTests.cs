using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Application.Sharing;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Folders;
using TaxVision.CloudStorage.Domain.Quotas;
using TaxVision.CloudStorage.Domain.Sharing;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>
/// V2-F5-L14 (GAP-13): oficina cuya suscripción no da acceso (Cancelled o Expired): sin subidas ni enlaces
/// públicos, con la cuota y los datos intactos.
/// </summary>
public sealed class StorageAccessStateTests
{
    private const long QuotaBytes = 2_000_000;
    private static readonly RequestAuditContext Audit = new(null, null, "corr-access");

    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly FakeStorageLimitRepository _limits = new();
    private readonly FakeShareLinkRepository _shares = new();
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeFolderRepository _folders = new();

    [Fact]
    public Task Cancelled_subscription_blocks_access() => AssertBlocksAccessAsync("Cancelled");

    [Fact]
    public Task Expired_subscription_blocks_access() => AssertBlocksAccessAsync("Expired");

    [Fact]
    public async Task Reactivated_subscription_restores_public_links()
    {
        var file = SeedFile();
        var (_, token) = SeedLink(file.Id, ShareResourceType.File);
        await ApplyAsync(1, "Expired", grantsAccess: false);
        await EnablePublicSharingAsync();

        await ApplyAsync(2, "Active", grantsAccess: true);

        Assert.Equal(ShareAccessOutcome.Redirect, (await ResolvePublicAsync(token)).Outcome);
        Assert.Equal(ShareMetaOutcome.Available, (await ResolveMetaAsync(token)).Outcome);
        Assert.True((await CreatePublicLinkAsync(file.Id)).IsSuccess);
    }

    private async Task AssertBlocksAccessAsync(string status)
    {
        var file = SeedFile();
        var (fileLink, fileToken) = SeedLink(file.Id, ShareResourceType.File);
        var folder = SeedFolder();
        var (folderLink, folderToken) = SeedLink(folder.Id, ShareResourceType.Folder);
        await ApplyAsync(1, "Active", grantsAccess: true);
        await EnablePublicSharingAsync();
        var limit = (await _limits.GetAsync(_tenantId, CancellationToken.None))!;
        limit.Commit(500);

        await ApplyAsync(2, status, grantsAccess: false);

        // Sin subidas.
        Assert.Equal(QuotaErrors.Suspended.Code, limit.Reserve(1).Error.Code);
        // Sin enlaces públicos nuevos.
        Assert.True((await CreatePublicLinkAsync(file.Id)).IsFailure);
        // Los enlaces públicos que ya existían no sirven nada.
        Assert.Equal(ShareAccessOutcome.Denied, (await ResolvePublicAsync(fileToken)).Outcome);
        Assert.Equal(ShareMetaOutcome.NotFound, (await ResolveMetaAsync(fileToken)).Outcome);
        Assert.Equal(PublicFolderOutcome.Denied, (await ResolveFolderAsync(folderToken)).Outcome);
        Assert.Equal(PublicZipOutcome.Denied, (await PrepareZipAsync(folderToken)).Outcome);
        // Cuota y datos conservados: nada se borra ni se revoca.
        Assert.Equal(QuotaBytes, limit.MaxBytes);
        Assert.Equal(500, limit.UsedBytes);
        Assert.Equal(ShareStatus.Active, fileLink.Status);
        Assert.Equal(ShareStatus.Active, folderLink.Status);
        Assert.Equal(FileStatus.Available, file.Status);
    }

    private Task ApplyAsync(long revision, string status, bool grantsAccess) =>
        TenantEntitlementsChangedQuotaConsumer.Handle(
            new TenantEntitlementsChangedIntegrationEvent
            {
                TenantId = _tenantId,
                CorrelationId = "corr-access",
                RevisionNumber = revision,
                ChangedKeys = [],
                PlanCode = "pro",
                SubscriptionStatus = status,
                SeatCount = 1,
                AvailableSeatCount = 1,
                // Subscription conserva los límites aunque apague los módulos.
                EntitlementValues = new Dictionary<string, string>
                {
                    ["storage.max_bytes"] = QuotaBytes.ToString(),
                    ["module.documents"] = grantsAccess.ToString(),
                },
                GrantsAccess = grantsAccess,
            },
            _limits,
            Options.Create(new CloudStorageOptions()),
            new FakeUnitOfWork(),
            new QuietCorrelation(),
            CancellationToken.None
        );

    private FileObject SeedFile()
    {
        var key = ObjectKey.Create($"tenants/{_tenantId:N}/tenant/documents/2025/{Guid.NewGuid():N}.pdf").Value;
        var file = FileObject
            .Register(
                Guid.NewGuid(),
                _tenantId,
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
        _files.Seed(file);
        return file;
    }

    private Folder SeedFolder()
    {
        var folder = Folder
            .Create(
                Guid.NewGuid(),
                _tenantId,
                OwnerType.Tenant,
                null,
                null,
                FolderName.Create("Clients").Value,
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        _folders.Seed(folder);
        var file = SeedFile();
        file.MoveToFolder(folder.Id, DateTime.UtcNow.AddMinutes(-5));
        return folder;
    }

    private (ShareLink Link, string Token) SeedLink(Guid resourceId, ShareResourceType type)
    {
        var (link, token) = ShareLink
            .Create(
                Guid.NewGuid(),
                _tenantId,
                resourceId,
                type,
                ShareVisibility.Public,
                SharePermission.Download,
                null,
                null,
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        _shares.Seed(link);
        return (link, token);
    }

    // SP-06: las oficinas nacen sin enlaces públicos; esta los tenía encendidos.
    private async Task EnablePublicSharingAsync() =>
        (await _limits.GetAsync(_tenantId, CancellationToken.None))!.EnablePublicSharing();

    private Task<BuildingBlocks.Results.Result<CreatedShareLinkResponse>> CreatePublicLinkAsync(Guid fileId) =>
        CreateShareLinkHandler.Handle(
            new CreateShareLinkCommand(
                _tenantId,
                Guid.NewGuid(),
                new StorageActorScope(false, null),
                false,
                fileId,
                ShareVisibility.Public,
                SharePermission.Download,
                "long-enough-1",
                null,
                null,
                [],
                [],
                [],
                Audit
            ),
            _files,
            _shares,
            _limits,
            new FakeShareLinkPasswordHasher(),
            new FakeStorageAuditRepository(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeMessageBus(),
            new FakeUnitOfWork(),
            CancellationToken.None
        );

    private Task<ShareAccessResult> ResolvePublicAsync(string token) =>
        ResolvePublicShareHandler.Handle(
            new ResolvePublicShareQuery(token, null, null, null, null, null),
            _shares,
            _files,
            _folders,
            new FakeObjectStorage(),
            _limits,
            new FakeStoragePlatformSettingsProvider(),
            new FakeStorageAuditRepository(),
            Options.Create(new CloudStorageOptions()),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeMessageBus(),
            new FakeUnitOfWork(),
            CancellationToken.None
        );

    private Task<ShareMetaResult> ResolveMetaAsync(string token) =>
        ResolvePublicShareMetaHandler.Handle(
            new ResolvePublicShareMetaQuery(token, null, null),
            _shares,
            _files,
            _folders,
            _limits,
            new FakeSystemClock(DateTime.UtcNow),
            CancellationToken.None
        );

    private Task<PublicFolderContentsResult> ResolveFolderAsync(string token) =>
        ResolvePublicFolderContentsHandler.Handle(
            new ResolvePublicFolderContentsQuery(token, null, null, null),
            _shares,
            _files,
            _folders,
            _limits,
            new FakeSystemClock(DateTime.UtcNow),
            CancellationToken.None
        );

    private Task<PublicZipResult> PrepareZipAsync(string token) =>
        PreparePublicFolderZipHandler.Handle(
            new PreparePublicFolderZipQuery(token, null, null, null, Audit),
            _shares,
            _files,
            _folders,
            _limits,
            new FakeStoragePlatformSettingsProvider(),
            new FakeStorageAuditRepository(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            CancellationToken.None
        );

    private sealed class QuietCorrelation : ICorrelationContext
    {
        public string CorrelationId => "corr-access";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => new Noop();

        private sealed class Noop : IDisposable
        {
            public void Dispose() { }
        }
    }
}
