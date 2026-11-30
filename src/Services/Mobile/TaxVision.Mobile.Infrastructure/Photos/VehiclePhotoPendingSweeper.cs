using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence;

namespace TaxVision.Mobile.Infrastructure.Photos;

/// <summary>
/// Descarta las fotos pendientes vencidas (sin resultado del escaneo pasado el plazo). CloudStorage no avisa todos
/// los rechazos; sin esto quedarían "verificando" para siempre. Las que están en revisión humana no tienen fecha y
/// no se barren. Si el archivo aparece después, el consumidor lo trata como huérfano y pide su borrado.
/// </summary>
public sealed class VehiclePhotoPendingSweeper(MobileDbContext db, TimeProvider clock)
{
    public const int BatchSize = 200;

    /// <summary>Barre un lote (todas las oficinas). Devuelve cuántas pendientes descartó.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var cutoff = now - VehiclePhoto.PendingTimeout;

        // Cruza oficinas a propósito (trabajo de sistema): filtro global ignorado de forma explícita.
        var stale = await db
            .Vehicles.IgnoreQueryFilters()
            .Where(x =>
                x.Photo.PendingFileId != null
                && x.Photo.PendingRequestedAtUtc != null
                && x.Photo.PendingRequestedAtUtc <= cutoff
            )
            .OrderBy(x => x.Photo.PendingRequestedAtUtc)
            .Take(BatchSize)
            .ToListAsync(ct);

        var discarded = 0;
        foreach (var vehicle in stale)
            if (vehicle.DiscardPendingPhoto(vehicle.Photo.PendingFileId!.Value, VehiclePhotoFailure.TimedOut))
                discarded++;
        if (discarded > 0)
            await db.SaveChangesAsync(ct);
        return discarded;
    }
}
