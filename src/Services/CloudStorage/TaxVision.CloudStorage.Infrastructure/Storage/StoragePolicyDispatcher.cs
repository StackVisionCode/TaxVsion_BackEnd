using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.RateLimiting;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>Applies the same CRM storage mode to any registered cloud provider adapter.</summary>
public sealed class StoragePolicyDispatcher(
    CloudStorageDbContext db,
    IEnumerable<IStoragePolicyProviderAdapter> adapters,
    ITenantEntitlementModulesReader modules,
    ExternalDriveEntitlement externalDrive
) : IStoragePolicyDispatcher
{
    // Módulo que vende las copias a la nube de la oficina.
    internal const string RequiredModule = "documents";

    /// <summary>
    /// Fotos de perfil, grabaciones (con sus pistas y transcripciones) y fotos de vehículo no se espejan al
    /// Drive/OneDrive/Dropbox de la oficina: allá el borrado (foto reemplazada, retención) nunca llegaría.
    /// F2-07 (CG-06): se suman Recordings y Transcripts.
    /// </summary>
    public static readonly FolderType[] MirrorExcludedFolders =
    [
        FolderType.Avatars,
        FolderType.Recordings,
        FolderType.RecordingTracks,
        FolderType.Transcripts,
        FolderType.VehiclePhotos,
    ];

    public static bool SkipsMirror(string? folderType) =>
        MirrorExcludedFolders.Any(excluded =>
            string.Equals(folderType, excluded.ToString(), StringComparison.OrdinalIgnoreCase)
        );

    public async Task CopyAvailableFileAsync(FileAvailableIntegrationEvent message, CancellationToken ct)
    {
        if (SkipsMirror(message.FolderType))
            return;

        var policy = await db
            .StoragePolicies.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TenantId == message.TenantId, ct);
        if (policy is null || policy.Mode is not ("primary" or "both"))
            return;
        // Oficina sin el módulo o sin External Drive: no se copia a su nube.
        if (!await CanCopyAsync(message.TenantId, ct))
            return;
        await Resolve(policy.ProviderId).CopyAvailableFileAsync(message, ct);
    }

    /// <summary>Corre el respaldo si la política lo pide y la oficina puede copiar. False = no corrió (sigue pendiente).</summary>
    public async Task<bool> BackupTenantAsync(Guid tenantId, CancellationToken ct)
    {
        var policy = await db
            .StoragePolicies.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId, ct);
        if (policy is null || policy.Mode != "backup" || !await CanCopyAsync(tenantId, ct))
            return false;
        await Resolve(policy.ProviderId).BackupTenantAsync(tenantId, ct);
        return true;
    }

    /// <summary>Módulo que vende las copias y External Drive: sin cualquiera de los dos, la política se comporta como crm.</summary>
    public async Task<bool> CanCopyAsync(Guid tenantId, CancellationToken ct) =>
        await modules.HasModuleAsync(tenantId, RequiredModule, ct) && await externalDrive.IsEntitledAsync(tenantId, ct);

    private IStoragePolicyProviderAdapter Resolve(string providerId) =>
        adapters.FirstOrDefault(adapter =>
            string.Equals(adapter.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)
        )
        ?? throw new InvalidOperationException($"No storage policy adapter is registered for provider '{providerId}'.");
}
