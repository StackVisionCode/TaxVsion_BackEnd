namespace TaxVision.CloudStorage.Application.Abstractions;

/// <summary>
/// Flag per-item: cuando <see cref="Enabled"/> es true el portal del cliente precarga sus
/// <c>CustomerDocumentAccessRule</c> y las aplica como deny en lectura/mutación; staff no se toca.
/// PB-05 (D-85): encendido por defecto; "false" solo como reversa.
/// </summary>
public sealed class CloudStoragePerItemAccessOptions
{
    public const string SectionName = "CloudStorage:PerItemAccess";

    public bool Enabled { get; set; } = true;
}
