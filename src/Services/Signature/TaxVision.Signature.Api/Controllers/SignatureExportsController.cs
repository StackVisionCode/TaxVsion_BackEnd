using System.Globalization;
using System.IO.Compression;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Csv;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Application.Exports;
using Wolverine;

namespace TaxVision.Signature.Api.Controllers;

public sealed record ExportSignedDocumentsRequest(DateTime FromUtc, DateTime ToUtc);

/// <summary>
/// DV2-23b: el TenantAdmin baja en un ZIP los PDF sellados de sus solicitudes completadas, con <c>manifest.csv</c>.
/// La lista y la auditoría van por el bus; los bytes se piden uno a uno a CloudStorage por el mismo cliente M2M de
/// las entregas y se escriben directo en la respuesta, sin copias. El operador no exporta.
/// </summary>
[ApiController]
[Route("signature/exports")]
[Authorize]
[AllowActorTypes(ActorType.TenantAdmin)]
[DenyPlatformAdmin]
public sealed class SignatureExportsController(
    IMessageBus bus,
    ISignatureCloudStorageClient storage,
    ILogger<SignatureExportsController> logger
) : ControllerBase
{
    private const string ManifestName = "manifest.csv";

    private static readonly string[] ManifestHeaders =
    [
        "request_reference",
        "request_title",
        "document_title",
        "completed_at_utc",
        "file_name",
        "status",
    ];

    // ---------- POST /signature/exports/signed-documents ----------
    [HttpPost("signed-documents")]
    [ClosedTenantExportRoute]
    [HasPermission(SignaturePermissions.DocumentExport)]
    [RateLimit("signature.i.document_export")]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SignedDocuments([FromBody] ExportSignedDocumentsRequest body, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out var userId))
            return Unauthorized();

        var listed = await bus.InvokeAsync<Result<SealedDocumentsExport>>(
            new ListSealedDocumentsForExportQuery(tenantId, body.FromUtc, body.ToUtc),
            ct
        );
        if (listed.IsFailure)
            return StatusCode(listed.Error.ToHttpStatusCode(), listed.Error);
        var export = listed.Value;

        // Sin auditoría no sale el ZIP.
        if (export.Documents.Count > 0)
        {
            var audited = await bus.InvokeAsync<Result<Guid>>(
                new RecordSignedDocumentsExportCommand(
                    tenantId,
                    userId,
                    export.FromUtc,
                    export.ToUtc,
                    export.RequestIds,
                    export.Documents.Count
                ),
                ct
            );
            if (audited.IsFailure)
                return StatusCode(audited.Error.ToHttpStatusCode(), audited.Error);
        }

        Response.ContentType = "application/zip";
        Response.Headers.ContentDisposition =
            $"attachment; filename=\"signed-documents-{export.FromUtc:yyyyMMdd}-{export.ToUtc:yyyyMMdd}.zip\"";

        // ZipArchive escribe el directorio central de forma síncrona al cerrar; Kestrel lo prohíbe por defecto.
        var bodyControl = HttpContext.Features.Get<IHttpBodyControlFeature>();
        if (bodyControl is not null)
            bodyControl.AllowSynchronousIO = true;

        var manifestRows = new List<IReadOnlyList<string?>>(export.Documents.Count);
        using (var zip = new ZipArchive(Response.Body, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var document in export.Documents)
            {
                var included = await WriteDocumentAsync(zip, tenantId, document, ct);
                manifestRows.Add(ManifestRow(document, included));
            }

            // El manifiesto va al final: dice qué archivo no se pudo leer sin cortar el ZIP.
            var manifest = zip.CreateEntry(ManifestName, CompressionLevel.Fastest);
            await using var manifestStream = manifest.Open();
            await manifestStream.WriteAsync(CsvWriter.WriteWithBom(ManifestHeaders, manifestRows), ct);
        }
        return new EmptyResult();
    }

    // Un PDF a la vez: se pide, se escribe y se suelta antes de pedir el siguiente.
    private async Task<bool> WriteDocumentAsync(
        ZipArchive zip,
        Guid tenantId,
        SealedDocumentForExport document,
        CancellationToken ct
    )
    {
        var bytes = await storage.DownloadAsync(tenantId, document.SealedFileId, ct);
        if (bytes.IsFailure)
        {
            logger.LogWarning(
                "Sealed file {FileId} was left out of the export: {Error}.",
                document.SealedFileId,
                bytes.Error.Code
            );
            return false;
        }

        // Los PDF ya vienen comprimidos.
        var entry = zip.CreateEntry(document.EntryName, CompressionLevel.NoCompression);
        await using var entryStream = entry.Open();
        await entryStream.WriteAsync(bytes.Value, ct);
        return true;
    }

    private static IReadOnlyList<string?> ManifestRow(SealedDocumentForExport document, bool included) =>
        [
            document.RequestReference,
            NeutralizeFormula(document.RequestTitle),
            NeutralizeFormula(document.DocumentTitle),
            document.CompletedAtUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            document.EntryName,
            included ? "included" : "unavailable",
        ];

    // Un título que empieza con = + - @ se abriría como fórmula en Excel.
    private static string NeutralizeFormula(string value) =>
        value.Length > 0 && value[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
}
