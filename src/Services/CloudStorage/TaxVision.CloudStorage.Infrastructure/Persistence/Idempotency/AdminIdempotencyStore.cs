using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Idempotency;

/// <summary>Claves <c>Idempotency-Key</c> de las escrituras de plataforma.</summary>
public interface IAdminIdempotencyStore
{
    Task<AdminIdempotencyKey?> FindAsync(Guid operatorUserId, string key, CancellationToken ct);

    /// <summary>Reserva la clave; <c>false</c> si otro pedido la tomó primero.</summary>
    Task<bool> TryClaimAsync(AdminIdempotencyKey claim, CancellationToken ct);

    Task CompleteAsync(Guid id, int statusCode, string? responseJson, DateTime nowUtc, CancellationToken ct);

    /// <summary>Libera la clave (falló o venció) para que el reintento vuelva a correr.</summary>
    Task ReleaseAsync(Guid id, CancellationToken ct);
}

public sealed class EfAdminIdempotencyStore(CloudStorageDbContext db) : IAdminIdempotencyStore
{
    public Task<AdminIdempotencyKey?> FindAsync(Guid operatorUserId, string key, CancellationToken ct) =>
        db
            .AdminIdempotencyKeys.AsNoTracking()
            .FirstOrDefaultAsync(k => k.OperatorUserId == operatorUserId && k.Key == key, ct);

    public async Task<bool> TryClaimAsync(AdminIdempotencyKey claim, CancellationToken ct)
    {
        var entry = db.AdminIdempotencyKeys.Add(claim);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (ConflictException)
        {
            return false;
        }
        finally
        {
            entry.State = EntityState.Detached;
        }
    }

    public Task CompleteAsync(Guid id, int statusCode, string? responseJson, DateTime nowUtc, CancellationToken ct) =>
        db
            .AdminIdempotencyKeys.Where(k => k.Id == id)
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(k => k.ResponseStatusCode, statusCode)
                        .SetProperty(k => k.ResponseJson, responseJson)
                        .SetProperty(k => k.CompletedAtUtc, nowUtc),
                ct
            );

    public Task ReleaseAsync(Guid id, CancellationToken ct) =>
        db.AdminIdempotencyKeys.Where(k => k.Id == id).ExecuteDeleteAsync(ct);
}
