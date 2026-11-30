namespace TaxVision.CloudStorage.Application.Abstractions;

/// <summary>Revoca el token de la oficina en el proveedor, cuando el proveedor lo permite. Nunca toca archivos.</summary>
public interface ICloudProviderTokenRevoker
{
    Task<CloudProviderRevocationOutcome> RevokeAsync(
        string provider,
        string protectedRefreshToken,
        CancellationToken ct
    );
}
