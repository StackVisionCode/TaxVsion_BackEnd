using System.Globalization;
using System.IO.Compression;
using BuildingBlocks.Web.Csv;
using Microsoft.AspNetCore.Http.Features;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Exports;

namespace TaxVision.CloudStorage.Api.Common;

/// <summary>
/// Escribe el ZIP de la exportación de la oficina en un stream: cada archivo pasa del almacén a su entrada sin
/// copiarse en memoria, y al final va <c>manifest.csv</c> con lo que entró y lo que no se pudo leer.
/// </summary>
public static class OfficeFilesZip
{
    public const string Included = "included";
    public const string Unavailable = "unavailable";
    public const string Incomplete = "incomplete";

    private static readonly string[] ManifestHeaders = ["path", "size_bytes", "uploaded_at_utc", "sha256", "status"];

    /// <summary>Encabezados de descarga y el ZIP en el cuerpo de la respuesta (directo o por enlace de un solo uso).</summary>
    public static async Task WriteResponseAsync(
        HttpResponse response,
        IReadOnlyList<OfficeFilesExportEntry> entries,
        IObjectStorage storage,
        string bucket,
        ILogger logger,
        CancellationToken ct
    )
    {
        response.ContentType = "application/zip";
        response.Headers.ContentDisposition = $"attachment; filename=\"office-files-{DateTime.UtcNow:yyyyMMdd}.zip\"";
        response.Headers.CacheControl = "no-store";

        // ZipArchive escribe el directorio central de forma síncrona al cerrar; Kestrel lo prohíbe por defecto.
        var bodyControl = response.HttpContext.Features.Get<IHttpBodyControlFeature>();
        if (bodyControl is not null)
            bodyControl.AllowSynchronousIO = true;

        await WriteAsync(response.Body, entries, storage, bucket, logger, ct);
    }

    public static async Task WriteAsync(
        Stream destination,
        IReadOnlyList<OfficeFilesExportEntry> entries,
        IObjectStorage storage,
        string bucket,
        ILogger logger,
        CancellationToken ct
    )
    {
        var rows = new List<IReadOnlyList<string?>>(entries.Count);
        using (var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
                rows.Add(ManifestRow(entry, await WriteEntryAsync(zip, entry, storage, bucket, logger, ct)));

            var manifest = zip.CreateEntry(OfficeFilesExportLayout.ManifestName, CompressionLevel.Fastest);
            await using var manifestStream = manifest.Open();
            await manifestStream.WriteAsync(CsvWriter.WriteWithBom(ManifestHeaders, rows), ct);
        }
    }

    private static async Task<string> WriteEntryAsync(
        ZipArchive zip,
        OfficeFilesExportEntry entry,
        IObjectStorage storage,
        string bucket,
        ILogger logger,
        CancellationToken ct
    )
    {
        // Lo que ya no está en el almacén no abre una entrada vacía.
        if (!await storage.ExistsAsync(bucket, entry.ObjectKey, ct))
        {
            logger.LogWarning("File {FileId} was left out of the office export: object not found.", entry.FileId);
            return Unavailable;
        }

        var zipEntry = zip.CreateEntry(entry.EntryName, CompressionLevel.Fastest);
        // El formato ZIP solo guarda fechas desde 1980.
        if (entry.UploadedAtUtc.Year >= 1980)
            zipEntry.LastWriteTime = new DateTimeOffset(DateTime.SpecifyKind(entry.UploadedAtUtc, DateTimeKind.Utc));
        await using var entryStream = zipEntry.Open();
        try
        {
            await storage.DownloadAsync(bucket, entry.ObjectKey, entryStream, ct);
            return Included;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Una lectura cortada a mitad deja la entrada incompleta; el manifiesto lo dice y el ZIP sigue.
            logger.LogWarning(ex, "File {FileId} was cut short in the office export.", entry.FileId);
            return Incomplete;
        }
    }

    private static IReadOnlyList<string?> ManifestRow(OfficeFilesExportEntry entry, string status) =>
        [
            NeutralizeFormula(entry.EntryName),
            entry.SizeBytes.ToString(CultureInfo.InvariantCulture),
            entry.UploadedAtUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            entry.ChecksumSha256,
            status,
        ];

    // Una ruta que empieza con = + - @ se abriría como fórmula en Excel.
    private static string NeutralizeFormula(string value) =>
        value.Length > 0 && value[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
}
