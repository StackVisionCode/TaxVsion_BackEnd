using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TaxVision.Customer.Application.Abstractions;

namespace TaxVision.Customer.Infrastructure.Employees;

/// <summary>
/// DV2-23b: nombres del staff para el CSV del directorio. Pide <c>auth/users</c> con el token del actor (el TenantAdmin
/// que exporta), así Auth decide la oficina y el permiso. Nunca lanza: sin respuesta devuelve vacío.
/// </summary>
public sealed class AuthStaffNameDirectory(
    HttpClient httpClient,
    IActorAccessTokenReader actorToken,
    ILogger<AuthStaffNameDirectory> logger
) : IStaffNameDirectory
{
    private const int PageSize = 100;
    private const int MaxPages = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(Guid tenantId, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string>();
        if (actorToken.Current is not { Length: > 0 } token)
            return names;

        try
        {
            for (var page = 1; page <= MaxPages; page++)
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    $"auth/users?page={page}&size={PageSize}&accountKind=Staff"
                );
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await httpClient.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning(
                        "Staff names for tenant {TenantId} failed with {Status}.",
                        tenantId,
                        (int)response.StatusCode
                    );
                    return names;
                }

                var dto = await response.Content.ReadFromJsonAsync<PageDto>(Json, ct);
                foreach (var user in dto?.Items ?? [])
                    names[user.Id] = $"{user.Name} {user.LastName}".Trim();
                if (dto is null || dto.Page * dto.Size >= dto.TotalCount)
                    return names;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Staff names for tenant {TenantId} could not be read.", tenantId);
        }
        return names;
    }

    private sealed record UserDto(Guid Id, string? Name, string? LastName);

    private sealed record PageDto(IReadOnlyList<UserDto> Items, int Page, int Size, int TotalCount);
}
