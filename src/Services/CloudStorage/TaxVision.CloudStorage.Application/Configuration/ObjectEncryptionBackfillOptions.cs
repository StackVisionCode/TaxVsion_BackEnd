namespace TaxVision.CloudStorage.Application.Configuration;

/// <summary>
/// D-84 (SP-15): job que reescribe cifrados los objetos guardados antes del cifrado por defecto. En simulación solo
/// cuenta por bucket y lo deja en el log. Para copiar de verdad también hace falta <c>Minio:EncryptAtRest</c>.
/// </summary>
public sealed class ObjectEncryptionBackfillOptions
{
    public const string SectionName = "CloudStorage:EncryptionBackfill";

    public bool Enabled { get; set; } = true;

    /// <summary>True = solo cuenta; false = copia cada objeto sin cifrar sobre sí mismo con SSE-S3.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Objetos por página del listado (máximo 1000).</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>Tope de copias por segundo; 0 = sin tope.</summary>
    public int MaxCopiesPerSecond { get; set; } = 10;

    /// <summary>Pausa entre páginas, en milisegundos.</summary>
    public int BatchPauseMilliseconds { get; set; } = 500;
}
