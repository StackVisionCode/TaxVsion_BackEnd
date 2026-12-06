using BuildingBlocks.Messaging.TenantIntegrationEvents;

namespace TaxVision.Connectors.Application.Purge;

/// <summary>
/// V2-F5-L11: participante de Connectors. <see cref="ITenantPurgeParticipant.PurgeAsync"/> borra en la unidad abierta y
/// guarda en memoria los grants OAuth; <see cref="RevokeProviderGrantsAsync"/> los revoca en el proveedor ya confirmado.
/// </summary>
public interface IConnectorsTenantPurgeParticipant : ITenantPurgeParticipant
{
    /// <summary>Best-effort, una vez por conexión: un fallo se registra y no deshace el borrado. Devuelve las revocadas.</summary>
    Task<int> RevokeProviderGrantsAsync(CancellationToken ct);
}
