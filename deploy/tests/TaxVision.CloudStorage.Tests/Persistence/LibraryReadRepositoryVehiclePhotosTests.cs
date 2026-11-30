using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Library;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Tests.Application;
using TaxVision.CloudStorage.Tests.Integration;

namespace TaxVision.CloudStorage.Tests.Persistence;

/// <summary>Origen «Vehicle photos» contra SQL Server: predicado, recorte siempre activo, conteo y política sembrada.</summary>
public sealed class LibraryReadRepositoryVehiclePhotosTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _assigned = Guid.NewGuid();
    private readonly Guid _notAssigned = Guid.NewGuid();
    private FileObject _assignedPhoto = null!;
    private FileObject _otherPhoto = null!;
    private FileObject _undeclared = null!;

    public async Task InitializeAsync()
    {
        _assignedPhoto = VehiclePhotoTestFiles.Photo(_tenant, _assigned);
        _otherPhoto = VehiclePhotoTestFiles.Photo(_tenant, _notAssigned);
        _undeclared = VehiclePhotoTestFiles.Photo(_tenant, _assigned, declared: false);
        await using var db = NewContext();
        db.Files.AddRange(_assignedPhoto, _otherPhoto, _undeclared);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.Files.IgnoreQueryFilters().Where(f => f.TenantId == _tenant).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Only_declared_photos_of_assigned_customers_are_listed_and_counted()
    {
        var scope = LibraryAccessPolicy.ScopeFor(Access(viewAll: false), [LibrarySource.VehiclePhotos]);
        await using var db = NewContext();
        var repository = new LibraryReadRepository(db);

        var rows = await repository.SearchAsync(
            _tenant,
            scope,
            LibraryFilter.Create(new LibrarySearchRequest()).Value,
            100,
            CancellationToken.None
        );
        var counts = await repository.CountBySourceAsync(
            _tenant,
            scope,
            LibraryFilter.Create(new LibrarySearchRequest()).Value,
            CancellationToken.None
        );

        Assert.Equal(_assignedPhoto.Id, Assert.Single(rows).Id);
        Assert.Equal(1, counts[LibrarySource.VehiclePhotos]);
        Assert.NotNull(await repository.FindAsync(_tenant, scope, _assignedPhoto.Id, CancellationToken.None));
        Assert.Null(await repository.FindAsync(_tenant, scope, _otherPhoto.Id, CancellationToken.None));
    }

    [Fact]
    public async Task View_all_sees_every_declared_photo()
    {
        var scope = LibraryAccessPolicy.ScopeFor(Access(viewAll: true), [LibrarySource.VehiclePhotos]);
        await using var db = NewContext();

        var rows = await new LibraryReadRepository(db).SearchAsync(
            _tenant,
            scope,
            LibraryFilter.Create(new LibrarySearchRequest()).Value,
            100,
            CancellationToken.None
        );

        Assert.Equal(new[] { _assignedPhoto.Id, _otherPhoto.Id }.Order(), rows.Select(r => r.Id).Order());
    }

    [Fact]
    public async Task The_vehicle_photos_folder_policy_is_seeded()
    {
        await using var db = NewContext();

        var policy = await db.FolderFilePolicies.SingleAsync(p => p.FolderType == FolderType.VehiclePhotos);

        Assert.Equal(8_388_608, policy.MaxSizeBytes);
        Assert.False(policy.UsesPlanFileTypes);
        Assert.False(policy.UsesPlanFileSize);
        Assert.Contains(".webp", policy.AllowedExtensions);
    }

    private LibraryAccess Access(bool viewAll) =>
        new([LibrarySource.VehiclePhotos], true, viewAll, false, viewAll ? [] : [_assigned]);

    private CloudStorageDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<CloudStorageDbContext>()
                .UseSqlServer(CloudStorageIntegrationDatabase.ConnectionString)
                .Options,
            new FixedTenant(_tenant)
        );

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
