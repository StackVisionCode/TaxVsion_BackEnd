namespace TaxVision.Postmaster.Application.Abstractions;

/// <summary>CA-18 (D-100): no se pudo conectar al proveedor; nada salió y se puede probar con el de respaldo.</summary>
public sealed class EmailProviderUnreachableException(string providerCode, Exception inner)
    : Exception($"Email provider '{providerCode}' is unreachable.", inner)
{
    public string ProviderCode { get; } = providerCode;
}
