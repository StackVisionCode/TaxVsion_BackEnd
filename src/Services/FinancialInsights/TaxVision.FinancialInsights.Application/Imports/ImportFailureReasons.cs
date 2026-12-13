namespace TaxVision.FinancialInsights.Application.Imports;

/// <summary>Motivo de fallo tal como sale del servicio: lo guardado se traduce al leer, sin reescribirlo.</summary>
public static class ImportFailureReasons
{
    private const string ProviderPrefix = "OpenAi";
    private const string PublicPrefix = "Analysis";

    /// <summary>Quita el nombre del proveedor que analiza los estados de cuenta.</summary>
    public static string? ForResponse(string? reason) =>
        reason is not null && reason.StartsWith(ProviderPrefix, StringComparison.OrdinalIgnoreCase)
            ? PublicPrefix + reason[ProviderPrefix.Length..]
            : reason;
}
