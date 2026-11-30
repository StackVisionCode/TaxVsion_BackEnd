using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Photos;

namespace TaxVision.Mobile.Infrastructure.CloudStorage;

/// <summary>
/// Entrega la foto ya normalizada a <c>POST internal/files/staging</c> de CloudStorage con el token de servicio.
/// CloudStorage solo la deja en su zona temporal y devuelve la referencia; no crea archivo ni cuenta cuota.
/// Lo dispara una petición del cliente: sin reintentos y sin lanzar.
/// </summary>
public sealed class CloudStorageVehiclePhotoStorage(
    HttpClient http,
    IServiceTokenAcquirer tokens,
    ILogger<CloudStorageVehiclePhotoStorage> logger
) : IVehiclePhotoStorage
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Error Unavailable = new(
        "CloudStorageClient.RequestFailed",
        "The file service is unavailable right now. Try again later."
    );

    public async Task<Result<VehiclePhotoSource>> StageAsync(
        Guid tenantId,
        Guid fileId,
        byte[] content,
        string contentType,
        CancellationToken ct
    )
    {
        var token = await tokens.GetTokenAsync(tenantId, ct);
        if (string.IsNullOrWhiteSpace(token))
            return Result.Failure<VehiclePhotoSource>(Unavailable);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "internal/files/staging");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = Form(fileId, content, contentType);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "CloudStorage rejected the vehicle photo {FileId} with {Status}.",
                    fileId,
                    (int)response.StatusCode
                );
                return Result.Failure<VehiclePhotoSource>(Unavailable);
            }
            var staged = await response.Content.ReadFromJsonAsync<StagedDto>(Json, ct);
            return staged is { Bucket.Length: > 0, ObjectKey.Length: > 0 }
                ? Result.Success(new VehiclePhotoSource(staged.Bucket, staged.ObjectKey))
                : Result.Failure<VehiclePhotoSource>(Unavailable);
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException
                || (ex is TaskCanceledException && !ct.IsCancellationRequested)
            )
        {
            logger.LogWarning(ex, "Could not stage the vehicle photo {FileId}.", fileId);
            return Result.Failure<VehiclePhotoSource>(Unavailable);
        }
    }

    private static MultipartFormDataContent Form(Guid fileId, byte[] content, string contentType)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return new MultipartFormDataContent
        {
            { new StringContent(fileId.ToString("D")), "fileId" },
            { new StringContent(VehiclePhotoMessages.FolderType), "folderType" },
            { file, "file", $"{fileId:N}.webp" },
        };
    }

    private sealed record StagedDto(string? Bucket, string? ObjectKey);
}
