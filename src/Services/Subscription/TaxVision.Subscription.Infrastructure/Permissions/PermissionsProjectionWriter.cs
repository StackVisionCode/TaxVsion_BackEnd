using BuildingBlocks.Permissions;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Permissions;

namespace TaxVision.Subscription.Infrastructure.Permissions;

/// <summary>
/// Opción B — persiste el snapshot que trajo <see cref="IPermissionsSnapshotClient"/> para que la
/// PRÓXIMA request encuentre fila local. Wrapper angosto sobre el repositorio de proyección que ya
/// existía (RBAC Fase 7), con el mismo upsert idempotente que usan los consumers de Auth.
///
/// <para>
/// Corre dentro del pipeline HTTP de autorización, no en un consumer: dos requests concurrentes del
/// mismo usuario pueden chocar contra el índice único (TenantId, UserId). Ese conflicto se traga —
/// significa que el otro request ya persistió la misma fila, y ésta ya decidió con el snapshot
/// recién traído de Auth.
/// </para>
/// </summary>
internal sealed class PermissionsProjectionWriter(
    IUserPermissionsProjectionRepository repository,
    IUnitOfWork unitOfWork,
    ILogger<PermissionsProjectionWriter> logger
) : IUserPermissionsProjectionWriter
{
    public async Task PersistSnapshotAsync(
        Guid tenantId,
        Guid userId,
        RemotePermissionsSnapshot snapshot,
        CancellationToken ct = default
    )
    {
        try
        {
            var existing = await repository.GetAsync(tenantId, userId, ct);
            if (existing is null)
            {
                var projection = UserPermissionsProjection.Create(
                    tenantId,
                    userId,
                    snapshot.PermissionsVersion,
                    snapshot.PermissionCodes,
                    snapshot.RoleIds
                );
                await repository.AddAsync(projection, ct);
            }
            else
            {
                existing.ApplyIfNewer(snapshot.PermissionsVersion, snapshot.PermissionCodes, snapshot.RoleIds);
            }
            await unitOfWork.SaveChangesAsync(ct);
        }
        // El contexto convierte el choque del índice único en ConflictException.
        catch (Exception ex) when (ex is ConflictException or DbUpdateException)
        {
            // La fila que no entró se suelta: si no, el siguiente guardado de esta petición volvería a fallar.
            if (unitOfWork is DbContext db)
                foreach (var entry in db.ChangeTracker.Entries<UserPermissionsProjection>().ToList())
                    entry.State = EntityState.Detached;
            logger.LogInformation(
                ex,
                "Permissions projection write raced for user {UserId} in tenant {TenantId} — another request already persisted it.",
                userId,
                tenantId
            );
        }
    }
}
