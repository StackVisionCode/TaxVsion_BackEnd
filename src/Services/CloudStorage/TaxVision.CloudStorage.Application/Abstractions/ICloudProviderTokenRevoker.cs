namespace TaxVision.CloudStorage.Application.Abstractions;

/// <summary>Revoca el token de la oficina en el proveedor, cuando el proveedor lo permite. Nunca toca archivos.</summary>
public interface ICloudProviderTokenRevoker
{
    /// <param name="clientId">App con la que se conectó; null = conexión de antes de guardarla.</param>
    Task<CloudProviderRevocationOutcome> RevokeAsync(
        string provider,
        string protectedRefreshToken,
        string? clientId,
        CancellationToken ct
    );
}
