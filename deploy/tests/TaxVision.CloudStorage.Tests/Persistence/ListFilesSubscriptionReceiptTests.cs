using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Files;
using TaxVision.CloudStorage.Application.Files.Queries;
using TaxVision.CloudStorage.Application.Folders;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;
using TaxVision.CloudStorage.Tests.Application;

namespace TaxVision.CloudStorage.Tests.Persistence;

/// <summary>Los recibos de la suscripción no salen en Documents ni en la papelera.</summary>
public sealed class ListFilesSubscriptionReceiptTests
{
    private static readonly Guid Tenant = OwnerMediatedFiles.Tenant;

    private sealed class TenantContext(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid tenantId) { }
    }

    [Fact]
    public async Task Staff_does_not_see_subscription_receipts_in_files_folders_or_the_bin()
    {
        var start = DateTime.UtcNow;
        var receipt = OwnerMediatedFiles.Create(OwnerType.SaaSPayment, FolderType.SaaSReceipts, true, null, start);
        var document = OwnerMediatedFiles.Create(
            OwnerType.Tenant,
            FolderType.Documents,
            true,
            null,
            start.AddMinutes(1)
        );
        var deleted = OwnerMediatedFiles.Create(OwnerType.SaaSPayment, FolderType.SaaSReceipts, true, null, start);
        Assert.True(deleted.SoftDelete(start, TimeSpan.FromDays(30)).IsSuccess);
        await using var db = await NewDbAsync(receipt, document, deleted);

        var staff = await List(db, new StorageActorScope(false, null) { TenantId = Tenant, HidesOwnerMediated = true });
        var service = await List(db, new StorageActorScope(false, null) { IsService = true });
        var folder = await InRoot(db, excludeOwnerMediated: true);
        var bin = await new FileObjectRepository(db).ListSoftDeletedLooseAsync(Tenant, 0, 50, true, [], default);

        Assert.Equal(document.Id, Assert.Single(staff).Id);
        Assert.Contains(service, f => f.Id == receipt.Id);
        Assert.Equal(document.Id, Assert.Single(folder).Id);
        Assert.Empty(bin);
    }

    private static Task<IReadOnlyList<FileObject>> InRoot(CloudStorageDbContext db, bool excludeOwnerMediated) =>
        new FileObjectRepository(db).ListInFolderAsync(
            Tenant,
            null,
            null,
            null,
            null,
            null,
            new FolderContentsFilter(),
            null,
            null,
            excludeOwnerMediated,
            default
        );

    private static Task<IReadOnlyList<FileResponse>> List(CloudStorageDbContext db, StorageActorScope scope) =>
        ListFilesHandler.Handle(
            new ListFilesQuery(Tenant, scope, null, null, 0, 50),
            new FileObjectRepository(db),
            CancellationToken.None
        );

    private static async Task<CloudStorageDbContext> NewDbAsync(params FileObject[] files)
    {
        var db = new CloudStorageDbContext(
            new DbContextOptionsBuilder<CloudStorageDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new TenantContext(Tenant)
        );
        db.Files.AddRange(files);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }
}
