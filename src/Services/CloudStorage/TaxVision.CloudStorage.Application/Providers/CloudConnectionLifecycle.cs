using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Application.Providers;

/// <summary>
/// Retirada de External Drive (COM-006): suspender al perder el derecho, reactivar dentro de la gracia, avisar 7
/// días antes y revocar al vencer, y revocar cuando el proveedor rechaza el token. Cambia los agregados y deja la
/// auditoría; NO guarda: guarda quien llama y publica los avisos después. Nunca borra archivos en la nube externa.
/// </summary>
public sealed class CloudConnectionLifecycle(
    ITenantCloudConnectionRepository connections,
    ICloudProviderTokenRevoker revoker
)
{
    private const string System = CloudConnectionAuditEntry.SystemActor;

    public async Task<IReadOnlyList<CloudConnectionNotice>> SuspendAsync(
        Guid tenantId,
        CloudConnectionStateReason reason,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var notices = new List<CloudConnectionNotice>();
        foreach (var connection in await connections.ListByTenantAsync(tenantId, ct))
        {
            if (!connection.IsActive || !Audit(connection.Suspend(reason, System, nowUtc)))
                continue;
            notices.Add(CloudConnectionNotice.For(connection, CloudConnectionNoticeKind.Suspended, reason, nowUtc));
        }
        return notices;
    }

    /// <summary>Recuperó el derecho: las Suspended dentro de la gracia vuelven a Active. Devuelve cuántas.</summary>
    public async Task<int> ReactivateAsync(Guid tenantId, DateTime nowUtc, CancellationToken ct)
    {
        var reactivated = 0;
        foreach (var connection in await connections.ListByTenantAsync(tenantId, ct))
        {
            if (connection.State == CloudConnectionState.Suspended && Audit(connection.Reactivate(System, nowUtc)))
                reactivated++;
        }
        return reactivated;
    }

    /// <summary>Barrido de la oficina: aviso previo (una vez) y revocación de las gracias vencidas.</summary>
    public async Task<IReadOnlyList<CloudConnectionNotice>> SweepGraceAsync(
        Guid tenantId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var notices = new List<CloudConnectionNotice>();
        foreach (var connection in await connections.ListByTenantAsync(tenantId, ct))
        {
            if (connection.IsGraceOver(nowUtc))
                notices.AddRange(await RevokeExpiredAsync(connection, nowUtc, ct));
            else if (connection.NeedsGraceWarning(nowUtc))
                notices.Add(WarnGraceEnding(connection, nowUtc));
            else if (connection.AdminNoticePending)
                notices.Add(TellProviderRejected(connection, nowUtc));
            if (connection.NeedsReconnectNotice)
                notices.Add(TellReconnectRequired(connection, nowUtc));
        }
        return notices;
    }

    /// <summary>
    /// El proveedor rechazó el token en una copia: Revoked sin pedir revocación (ya no sirve). El aviso queda
    /// pendiente y lo publica el barrido con outbox.
    /// </summary>
    public bool RejectByProvider(TenantCloudConnection connection, DateTime nowUtc) =>
        Audit(connection.Revoke(CloudConnectionStateReason.ProviderRejected, System, nowUtc));

    // Se pide la revocación con el token aún guardado; si falla, el token local se borra igual y queda registrado.
    private async Task<IReadOnlyList<CloudConnectionNotice>> RevokeExpiredAsync(
        TenantCloudConnection connection,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var outcome = await revoker.RevokeAsync(
            connection.Provider,
            connection.ProtectedRefreshToken,
            connection.ClientId,
            ct
        );
        var revoked = connection.Revoke(CloudConnectionStateReason.GraceExpired, System, nowUtc);
        if (revoked.IsFailure)
            return [];
        revoked.Value.AddDetail($"provider-revocation:{outcome}");
        connections.AddAudit(revoked.Value);
        return
        [
            CloudConnectionNotice.For(
                connection,
                CloudConnectionNoticeKind.Revoked,
                CloudConnectionStateReason.GraceExpired,
                nowUtc
            ),
        ];
    }

    private static CloudConnectionNotice TellProviderRejected(TenantCloudConnection connection, DateTime nowUtc)
    {
        connection.MarkAdminNoticeSent();
        return CloudConnectionNotice.For(
            connection,
            CloudConnectionNoticeKind.ProviderRejected,
            CloudConnectionStateReason.ProviderRejected,
            nowUtc
        );
    }

    // D-93: una sola vez por conexión; la conexión sigue copiando hasta que la reconecten.
    private static CloudConnectionNotice TellReconnectRequired(TenantCloudConnection connection, DateTime nowUtc)
    {
        connection.MarkReconnectNoticeSent(nowUtc);
        return CloudConnectionNotice.For(
            connection,
            CloudConnectionNoticeKind.ReconnectRequired,
            connection.StateReason ?? CloudConnectionStateReason.Connected,
            nowUtc
        );
    }

    private static CloudConnectionNotice WarnGraceEnding(TenantCloudConnection connection, DateTime nowUtc)
    {
        connection.MarkGraceWarningSent(nowUtc);
        return CloudConnectionNotice.For(
            connection,
            CloudConnectionNoticeKind.GraceEnding,
            connection.StateReason ?? CloudConnectionStateReason.EntitlementLost,
            nowUtc
        );
    }

    private bool Audit(BuildingBlocks.Results.Result<CloudConnectionAuditEntry> transition)
    {
        if (transition.IsFailure)
            return false;
        connections.AddAudit(transition.Value);
        return true;
    }
}
