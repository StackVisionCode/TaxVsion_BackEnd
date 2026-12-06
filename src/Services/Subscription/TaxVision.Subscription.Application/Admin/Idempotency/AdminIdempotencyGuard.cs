using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Admin;

namespace TaxVision.Subscription.Application.Admin.Idempotency;

public interface IAdminIdempotencyKeyRepository
{
    Task<AdminIdempotencyKey?> FindAsync(Guid operatorUserId, string route, string key, CancellationToken ct = default);

    Task AddAsync(AdminIdempotencyKey entry, CancellationToken ct = default);

    void Remove(AdminIdempotencyKey entry);
}

public enum AdminIdempotencyOutcome
{
    Proceed,
    Replay,
    Rejected,
}

public sealed record AdminIdempotencyDecision(
    AdminIdempotencyOutcome Outcome,
    int? StatusCode = null,
    string? ResponseBody = null,
    Error? Error = null
);

/// <summary>
/// Reserva, completa o libera una Idempotency-Key del panel. Cada paso guarda por su cuenta, fuera de la
/// transacción del comando: la reserva va antes del efecto y la respuesta después.
/// </summary>
public sealed class AdminIdempotencyGuard(
    IAdminIdempotencyKeyRepository repository,
    IUnitOfWork unitOfWork,
    TimeProvider clock
)
{
    public async Task<AdminIdempotencyDecision> BeginAsync(
        Guid operatorUserId,
        string route,
        string key,
        string bodyHash,
        CancellationToken ct = default
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var existing = await repository.FindAsync(operatorUserId, route, key, ct);

        if (existing is null)
        {
            var reserved = AdminIdempotencyKey.Reserve(operatorUserId, route, key, bodyHash, now);
            if (reserved.IsFailure)
                return Rejected(reserved.Error);
            await repository.AddAsync(reserved.Value, ct);
        }
        else if (existing.IsExpired(now))
            existing.Restart(bodyHash, now);
        else if (!existing.Matches(bodyHash))
            return Rejected(AdminIdempotencyErrors.Conflict);
        else if (existing.IsCompleted)
            return new AdminIdempotencyDecision(
                AdminIdempotencyOutcome.Replay,
                existing.ResponseStatusCode,
                existing.ResponseBody
            );
        else
            return Rejected(AdminIdempotencyErrors.InProgress);

        try
        {
            await unitOfWork.SaveChangesAsync(ct);
        }
        catch (ConflictException)
        {
            // Otro intento con la misma clave ganó la reserva.
            return Rejected(AdminIdempotencyErrors.InProgress);
        }

        return new AdminIdempotencyDecision(AdminIdempotencyOutcome.Proceed);
    }

    public async Task CompleteAsync(
        Guid operatorUserId,
        string route,
        string key,
        int statusCode,
        string? responseBody,
        CancellationToken ct = default
    )
    {
        var entry = await repository.FindAsync(operatorUserId, route, key, ct);
        if (entry is null)
            return;

        entry.Complete(statusCode, responseBody, clock.GetUtcNow().UtcDateTime);
        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>El intento falló sin efecto: se libera la clave para reintentar con la misma.</summary>
    public async Task ReleaseAsync(Guid operatorUserId, string route, string key, CancellationToken ct = default)
    {
        var entry = await repository.FindAsync(operatorUserId, route, key, ct);
        if (entry is null || entry.IsCompleted)
            return;

        repository.Remove(entry);
        await unitOfWork.SaveChangesAsync(ct);
    }

    private static AdminIdempotencyDecision Rejected(Error error) =>
        new(AdminIdempotencyOutcome.Rejected, Error: error);
}
