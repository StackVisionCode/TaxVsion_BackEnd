namespace TaxVision.CloudStorage.Application.Abstractions;

/// <summary>Resultado de pedir la revocación al proveedor. Pase lo que pase, el token local se borra.</summary>
public enum CloudProviderRevocationOutcome
{
    Revoked = 1,

    /// <summary>El proveedor no expone una revocación por token (OneDrive).</summary>
    NotSupported = 2,

    /// <summary>La llamada falló o el token ya no servía.</summary>
    Failed = 3,
}
