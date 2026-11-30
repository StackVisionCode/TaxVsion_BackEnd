using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files;
using TaxVision.CloudStorage.Application.Files.Queries;
using TaxVision.CloudStorage.Application.Library;
using TaxVision.CloudStorage.Application.Library.Queries;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Tests.Application.Library;

/// <summary>
/// Abrir una foto de vehículo desde la biblioteca (VEH-013, AR-4): basta mileage.view y la compuerta «solo por su
/// dueño» se levanta tras la búsqueda; los demás orígenes siguen pidiendo cloudstorage.file.download.
/// </summary>
public sealed class IssueLibraryDownloadUrlVehiclePhotoTests
{
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeLibraryReadRepository _library = new();
    private readonly List<IssueDownloadUrlQuery> _delegated = [];

    [Fact]
    public async Task Library_can_issue_the_url_of_an_owner_mediated_vehicle_photo()
    {
        var customer = Guid.NewGuid();
        var file = Seed(VehiclePhotoTestFiles.Photo(Tenant, customer));

        var result = await Issue(file, Access(canDownload: true, assigned: [customer]));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.False(Assert.Single(_delegated).Scope.HidesOwnerMediated);
    }

    [Fact]
    public async Task Unassigned_customer_photo_is_not_found()
    {
        var file = Seed(VehiclePhotoTestFiles.Photo(Tenant, Guid.NewGuid()));

        var result = await Issue(file, Access(canDownload: true, assigned: [Guid.NewGuid()]));

        Assert.Equal(FileErrors.NotFound, result.Error);
        Assert.Empty(_delegated);
    }

    [Fact]
    public async Task Mileage_view_is_enough_to_open_a_vehicle_photo_without_file_download()
    {
        var customer = Guid.NewGuid();
        var file = Seed(VehiclePhotoTestFiles.Photo(Tenant, customer));

        var result = await Issue(file, Access(canDownload: false, assigned: [customer]));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
    }

    [Fact]
    public async Task Other_sources_still_need_file_download()
    {
        var file = Seed(OwnerMediatedFiles.Create(OwnerType.Tenant, FolderType.Documents, available: true));

        var result = await Issue(file, Access(canDownload: false, assigned: [], viewAll: true));

        Assert.Equal(FileErrors.Forbidden, result.Error);
        Assert.Empty(_delegated);
    }

    [Fact]
    public async Task Without_mileage_view_a_vehicle_photo_is_not_opened()
    {
        var customer = Guid.NewGuid();
        var file = Seed(VehiclePhotoTestFiles.Photo(Tenant, customer));
        var access = Access(canDownload: true, assigned: [customer]) with { Openable = [] };

        var result = await Issue(file, access);

        Assert.Equal(FileErrors.Forbidden, result.Error);
    }

    [Fact]
    public async Task A_person_cannot_get_a_vehicle_photo_by_id()
    {
        var file = Seed(VehiclePhotoTestFiles.Photo(Tenant, Guid.NewGuid()));

        var result = await DelegateAsync(
            new IssueDownloadUrlQuery(file.TenantId, Guid.NewGuid(), Employee(), file.Id, Audit())
        );

        Assert.Equal(FileErrors.NotFound, ((Result<DownloadUrlResponse>)result!).Error);
    }

    private static readonly Guid Tenant = Guid.NewGuid();

    private static LibraryAccess Access(bool canDownload, Guid[] assigned, bool viewAll = false) =>
        new(
            [LibrarySource.Documents, LibrarySource.VehiclePhotos],
            canDownload,
            viewAll,
            ExplorerRestrict: false,
            assigned,
            Openable: [LibrarySource.VehiclePhotos]
        );

    private FileObject Seed(FileObject file)
    {
        _files.Seed(file);
        _library.Add(
            file.TenantId,
            new LibraryRow(
                file.Id,
                file.OriginalName,
                file.DeclaredContentType,
                file.SizeBytes,
                file.CreatedAtUtc,
                file.CreatedBy,
                file.TaxYear,
                file.OwnerType,
                file.OwnerId,
                file.FolderType,
                file.FolderId,
                file.SourceResourceType,
                file.SourceResourceId,
                file.SourceRole,
                file.RelatedCustomerId
            )
        );
        return file;
    }

    private Task<Result<DownloadUrlResponse>> Issue(FileObject file, LibraryAccess access) =>
        IssueLibraryDownloadUrlHandler.Handle(
            new IssueLibraryDownloadUrlQuery(file.TenantId, Guid.NewGuid(), access, Employee(), file.Id, Audit()),
            _library,
            new FakeFileOwnerVisibilityClient(),
            new FakeMessageBus { OnInvokeWithResult = DelegateAsync },
            CancellationToken.None
        );

    private async Task<object?> DelegateAsync(object message)
    {
        var query = (IssueDownloadUrlQuery)message;
        _delegated.Add(query);
        return await IssueDownloadUrlHandler.Handle(
            query,
            _files,
            new FakeStorageAuditRepository(),
            new FakeObjectStorage(),
            Options.Create(new CloudStorageOptions()),
            new FakeStoragePlatformSettingsProvider(),
            new FakeSystemClock(DateTime.UtcNow),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );
    }

    private static StorageActorScope Employee() => new(false, null) { HidesOwnerMediated = true };

    private static RequestAuditContext Audit() => new(null, null, Guid.NewGuid().ToString());
}
