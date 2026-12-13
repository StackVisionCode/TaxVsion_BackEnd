namespace TaxVision.FinancialInsights.Infrastructure.Processing;

public sealed class FinancialProcessingOptions
{
    public const string Section = "FinancialProcessing";
    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 10;

    // Un estado de cuenta real con pdftotext -layout: ~4 000 caracteres por página.
    public int MaxPages { get; set; } = 40;
    public int MaxVisionPages { get; set; } = 3;
    public int MaxTextCharacters { get; set; } = 160_000;

    // PB-18: respaldo sin la clave en la foto = valor de plataforma de financial.documents_per_month (Subscription).
    public int MaxDocumentsPerTenantMonth { get; set; } = 200;
    public string[] AllowedDownloadHosts { get; set; } = ["localhost", "127.0.0.1"];

    /// <summary>Ya no tiene efecto: el tapado de cuentas y SSN es fijo (F1-09). Queda para no romper configuraciones.</summary>
    [Obsolete("El tapado es fijo desde F1-09; este ajuste se ignora.")]
    public bool MaskAccountNumbers { get; set; } = true;

    /// <summary>
    /// Un documento que espera el escaneo más de estos minutos se consulta en CloudStorage, por si el aviso se perdió.
    /// </summary>
    public int PendingScanSweepMinutes { get; set; } = 15;

    /// <summary>Si tras estas horas el archivo sigue sin escanearse, el documento se rechaza y el lote puede cerrar.</summary>
    public int PendingScanTimeoutHours { get; set; } = 24;
}

public sealed class OpenAiFinancialOptions
{
    public const string Section = "OpenAI";
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gpt-5.4-mini";

    // Por tramo. En modelos que razonan, el razonamiento también gasta de este tope.
    public int MaxOutputTokens { get; set; } = 16_000;

    /// <summary>Vacío = no se manda (modelos sin razonamiento).</summary>
    public string ReasoningEffort { get; set; } = "low";

    /// <summary>El documento se analiza por tramos de páginas para que cada respuesta quepa.</summary>
    public int ChunkPages { get; set; } = 4;
    public int ChunkCharacters { get; set; } = 12_000;
}

public sealed class DocumentProcessingException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed record ExtractedPage(int Number, string Text, byte[]? ImageBytes = null, string? ImageMediaType = null);
