using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Correspondence.Application.Abstractions;
using TaxVision.Correspondence.Infrastructure.Customers;

namespace TaxVision.Correspondence.Infrastructure.CloudStorage;

/// <summary>
/// Implementación de <see cref="ICloudStorageClient"/> contra CloudStorage.Api — <c>POST /storage/files/{id}/download-url</c>
/// (Fase 8) y <c>GET /storage/files/{id}</c> (Fase 12, verificación best-effort) — mismo patrón exacto que
/// <c>CloudStorageOutboundAttachmentFetcher.FetchDownloadUrlAsync</c> (Postmaster) y
/// <c>SignatureCloudStorageClient.FetchDownloadUrlAsync</c>: token M2M vía
/// <see cref="ICorrespondenceServiceTokenAcquirer"/>, sin retry (a diferencia de <see cref="Connectors.ConnectorsClient"/>,
/// estas llamadas las dispara un request de usuario final, no vale la pena reintentar en el mismo request).
/// </summary>
internal sealed class CloudStorageClient(
    HttpClient httpClient,
    ICorrespondenceServiceTokenAcquirer tokenAcquirer,
    IRequestUserToken userToken,
    ILogger<CloudStorageClient> logger
) : ICloudStorageClient
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<Result<CloudStorageDownloadUrl>> GetDownloadUrlAsync(
        Guid tenantId,
        Guid fileId,
        CancellationToken ct = default
    )
    {
        var token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
        if (string.IsNullOrEmpty(token))
            return Result.Failure<CloudStorageDownloadUrl>(
                new Error(
                    "CloudStorageClient.ServiceAuthUnavailable",
                    "The file service is unavailable right now. Try again later."
                )
            );

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"storage/files/{fileId}/download-url");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                // El archivo recién copiado a CloudStorage puede seguir escaneándose: responde 403
                // File.NotAvailable hasta pasar a Available. Eso NO es terminal — se traduce a NotReady
                // (409) para que el front reintente su polling, igual que cuando el attachment aún no
                // está Downloaded. Un 403 con otro código (ej. Forbidden real) sí se propaga como fallo.
                if (response.StatusCode == HttpStatusCode.Forbidden && await IsScanPendingAsync(response, ct))
                    return Result.Failure<CloudStorageDownloadUrl>(
                        new Error(
                            "IncomingEmailAttachment.NotReady",
                            "The attachment is still being scanned by the system. Try again in a moment."
                        )
                    );

                // El SaveFileRequested que crea el archivo viaja por RabbitMQ: justo después de la
                // descarga el archivo todavía no existe. El handler decide si es espera o pérdida.
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return Result.Failure<CloudStorageDownloadUrl>(
                        new Error("CloudStorageClient.FileNotRegistered", "The attachment is not ready yet.")
                    );

                logger.LogWarning("CloudStorage download-url call failed ({Status}).", (int)response.StatusCode);
                return Result.Failure<CloudStorageDownloadUrl>(
                    new Error(
                        "CloudStorageClient.UnexpectedStatus",
                        "The file service returned an unexpected response. Try again later."
                    )
                );
            }

            var payload = await response.Content.ReadFromJsonAsync<DownloadUrlResponseDto>(Json, ct);
            return payload is null
                ? Result.Failure<CloudStorageDownloadUrl>(
                    new Error("CloudStorageClient.EmptyResponse", "Empty response from download-url.")
                )
                : Result.Success(new CloudStorageDownloadUrl(payload.DownloadUrl, payload.ExpiresAtUtc));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "CloudStorage download-url call threw for file {FileId}.", fileId);
            return Result.Failure<CloudStorageDownloadUrl>(new Error("CloudStorageClient.RequestFailed", ex.Message));
        }
    }

    /// <summary><c>GET /storage/files/{id}</c> con el token M2M del tenant.</summary>
    public async Task<Result<CloudStorageFileMetadata>> GetFileMetadataAsync(
        Guid tenantId,
        Guid fileId,
        CancellationToken ct = default
    )
    {
        var token = await tokenAcquirer.GetTokenAsync(tenantId, ct);
        return string.IsNullOrEmpty(token)
            ? Result.Failure<CloudStorageFileMetadata>(ServiceAuthUnavailable)
            : await LookupFileAsync(token, fileId, ct);
    }

    /// <summary>CN-01: con el token del empleado, CloudStorage aplica sus asignaciones y archivos privados.</summary>
    public async Task<Result<CloudStorageFileMetadata>> GetFileMetadataAsUserAsync(
        Guid fileId,
        CancellationToken ct = default
    )
    {
        var token = userToken.Current;
        return string.IsNullOrEmpty(token)
            ? Result.Failure<CloudStorageFileMetadata>(ServiceAuthUnavailable)
            : await LookupFileAsync(token, fileId, ct);
    }

    private static readonly Error ServiceAuthUnavailable = new(
        "CloudStorageClient.ServiceAuthUnavailable",
        "The file service is unavailable right now. Try again later."
    );

    private async Task<Result<CloudStorageFileMetadata>> LookupFileAsync(
        string token,
        Guid fileId,
        CancellationToken ct
    )
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"storage/files/{fileId}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                // COR-18: "ya no existe" no es lo mismo que "no se pudo preguntar".
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return Result.Failure<CloudStorageFileMetadata>(
                        new Error("CloudStorageClient.FileNotRegistered", "The file does not exist.")
                    );
                if (response.StatusCode == HttpStatusCode.Forbidden)
                    return Result.Failure<CloudStorageFileMetadata>(
                        new Error("CloudStorageClient.Forbidden", "You don't have access to this file.")
                    );

                logger.LogWarning("CloudStorage file lookup call failed ({Status}).", (int)response.StatusCode);
                return Result.Failure<CloudStorageFileMetadata>(
                    new Error(
                        "CloudStorageClient.UnexpectedStatus",
                        "The file service returned an unexpected response. Try again later."
                    )
                );
            }

            var payload = await response.Content.ReadFromJsonAsync<FileMetadataResponseDto>(Json, ct);
            return payload is null
                ? Result.Failure<CloudStorageFileMetadata>(
                    new Error("CloudStorageClient.EmptyResponse", "Empty response from file lookup.")
                )
                : Result.Success(
                    new CloudStorageFileMetadata(
                        payload.Id,
                        payload.DeclaredContentType,
                        payload.SizeBytes,
                        payload.OwnerType,
                        payload.OwnerId,
                        payload.FolderType
                    )
                );
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "CloudStorage file lookup call threw for file {FileId}.", fileId);
            return Result.Failure<CloudStorageFileMetadata>(new Error("CloudStorageClient.RequestFailed", ex.Message));
        }
    }

    /// <summary>Un 403 de CloudStorage es "aún escaneando" (retryable) solo si el body trae File.NotAvailable.</summary>
    private static async Task<bool> IsScanPendingAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorResponseDto>(Json, ct);
            return string.Equals(error?.Code, "File.NotAvailable", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return false;
        }
    }

    private sealed record DownloadUrlResponseDto(Guid FileId, Uri DownloadUrl, DateTime ExpiresAtUtc);

    private sealed record FileMetadataResponseDto(
        Guid Id,
        string DeclaredContentType,
        long SizeBytes,
        string? OwnerType,
        Guid? OwnerId,
        string? FolderType
    );

    private sealed record ErrorResponseDto(string? Code, string? Message);
}
