using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Infrastructure.CloudStorage;

/// <summary>
/// Cliente M2M hacia <c>POST storage/files/{id}/download-url</c> (molde: el de Notes). Requiere
/// <c>cloudstorage.file.download</c> en el cliente <c>mobile-worker</c>. Sin reintentos y sin lanzar.
/// </summary>
public sealed class CloudStorageVehiclePhotoUrlClient(HttpClient http, IServiceTokenAcquirer tokens)
    : IVehiclePhotoUrlClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<Result<VehiclePhotoUrlResponse>> GetUrlAsync(Guid tenantId, Guid fileId, CancellationToken ct)
    {
        var token = await tokens.GetTokenAsync(tenantId, ct);
        if (string.IsNullOrWhiteSpace(token))
            return Result.Failure<VehiclePhotoUrlResponse>(VehiclePhotoErrors.StorageUnavailable);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"storage/files/{fileId:D}/download-url");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return Result.Failure<VehiclePhotoUrlResponse>(VehiclePhotoErrors.NotFound);
            if (!response.IsSuccessStatusCode)
                return Result.Failure<VehiclePhotoUrlResponse>(VehiclePhotoErrors.StorageUnavailable);

            var dto = await response.Content.ReadFromJsonAsync<DownloadUrlDto>(Json, ct);
            return dto?.DownloadUrl is { } url
                ? Result.Success(new VehiclePhotoUrlResponse(fileId, url, dto.ExpiresAtUtc))
                : Result.Failure<VehiclePhotoUrlResponse>(VehiclePhotoErrors.StorageUnavailable);
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException
                || (ex is TaskCanceledException && !ct.IsCancellationRequested)
            )
        {
            return Result.Failure<VehiclePhotoUrlResponse>(VehiclePhotoErrors.StorageUnavailable);
        }
    }

    private sealed record DownloadUrlDto(Uri? DownloadUrl, DateTime ExpiresAtUtc);
}
