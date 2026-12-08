using System.Text.Json;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Platform;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Application.Quotas;

public interface IHeldFileRepository
{
    void Add(HeldFile held);
    void Remove(HeldFile held);
    Task<HeldFile?> GetAsync(Guid tenantId, Guid fileId, CancellationToken ct);

    /// <summary>Bytes de grabaciones, pistas y transcripciones en espera de la oficina.</summary>
    Task<long> SumRecordingBytesAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Los que caben ahora en su oficina, por prioridad y antigüedad (todas las oficinas).</summary>
    Task<IReadOnlyList<HeldFileRef>> ListReleasableAsync(int take, CancellationToken ct);

    /// <summary>Los avisados cuyo plazo terminó (todas las oficinas).</summary>
    Task<IReadOnlyList<HeldFileRef>> ListExpiredAsync(DateTime nowUtc, int take, CancellationToken ct);

    /// <summary>Oficinas con algo que avisar: cambió su nivel de uso o hay novedades en sus archivos en espera.</summary>
    Task<IReadOnlyList<Guid>> ListTenantsWithAlertsAsync(DateTime nowUtc, CancellationToken ct);

    Task<HeldFilesSummary> SummarizeAsync(Guid tenantId, CancellationToken ct);
    Task<IReadOnlyList<HeldFile>> ListUnannouncedAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Los que se borran antes de <paramref name="untilUtc"/> y aún no se avisaron.</summary>
    Task<IReadOnlyList<HeldFile>> ListExpiringAsync(Guid tenantId, DateTime untilUtc, CancellationToken ct);
}

public sealed record HeldFileRef(Guid TenantId, Guid FileId);

/// <summary>Todo lo que la oficina tiene en espera. <c>TotalBytes</c> no cuenta lo que ya tiene apartado.</summary>
public sealed record HeldFilesSummary(
    int Signatures,
    int Documents,
    int Recordings,
    long TotalBytes,
    DateTime? OldestHeldAtUtc
)
{
    public int Total => Signatures + Documents + Recordings;
}

/// <summary>Guarda en espera lo que no cupo. No guarda cambios: lo hace quien lo llama.</summary>
public sealed class HeldFileKeeper(
    IHeldFileRepository repository,
    IObjectStorage storage,
    IOptions<CloudStorageOptions> options,
    IStoragePlatformSettingsProvider platform,
    ISystemClock clock
)
{
    public Task<HeldFile?> GetAsync(Guid tenantId, Guid fileId, CancellationToken ct) =>
        repository.GetAsync(tenantId, fileId, ct);

    public void Remove(HeldFile held) => repository.Remove(held);

    /// <summary>Null si no se protege o si la oficina llegó al tope de grabaciones en espera.</summary>
    public async Task<HeldFile?> TryHoldAsync(
        SaveFileRequestedIntegrationEvent evt,
        OwnerType ownerType,
        FolderType folderType,
        string canonicalKey,
        long sizeBytes,
        string reason,
        CancellationToken ct
    )
    {
        if (!HeldFilePolicy.IsProtected(evt.RequestingService, folderType))
            return null;

        DateTime? expiresAtUtc = null;
        if (HeldFilePolicy.IsRecording(folderType))
        {
            var settings = await platform.GetAsync(ct);
            var held = await repository.SumRecordingBytesAsync(evt.TenantId, ct);
            if (held + sizeBytes > settings.HeldRecordingMaxBytes)
                return null;
            expiresAtUtc = clock.UtcNow.AddDays(settings.HeldRecordingRetentionDays);
        }

        var file = HeldFile.Create(
            evt.TenantId,
            evt.FileId,
            evt.RequestingService,
            ownerType,
            evt.OwnerId,
            folderType,
            evt.OriginalName,
            evt.ContentType,
            sizeBytes,
            JsonSerializer.Serialize(evt),
            reason,
            clock.UtcNow,
            expiresAtUtc
        );

        // El origen no se borra aquí: si el guardado falla, el reintento lo necesita. Lo limpia la regla de 24 h.
        var config = options.Value;
        var moved = await storage.ExistsAsync(config.TempBucket, canonicalKey, ct);
        await storage.CopyAsync(
            moved ? config.TempBucket : evt.SourceBucket,
            moved ? canonicalKey : evt.SourceObjectKey,
            config.HeldBucket,
            file.ObjectKey,
            ct
        );
        repository.Add(file);
        return file;
    }

    /// <summary>El pedido original, apuntando al objeto en espera.</summary>
    public SaveFileRequestedIntegrationEvent OriginalRequestOf(HeldFile held)
    {
        var request =
            JsonSerializer.Deserialize<SaveFileRequestedIntegrationEvent>(held.RequestJson)
            ?? throw new InvalidOperationException($"Held file {held.Id} has no readable request.");
        return request with { SourceBucket = options.Value.HeldBucket, SourceObjectKey = held.ObjectKey };
    }
}
