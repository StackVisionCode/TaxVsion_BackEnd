using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Platform.Providers;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Infrastructure.Storage.ProviderApps;

/// <summary>
/// Comprueba la app sin tocar ningún drive: pide un token con un código falso y mira qué rechaza el proveedor. Nunca
/// registra la respuesta.
/// </summary>
public sealed class DriveProviderAppTester(
    IHttpClientFactory clients,
    IOptions<GoogleDriveOptions> google,
    ILogger<DriveProviderAppTester> logger
) : IDriveProviderAppTester
{
    public const string ClientName = "drive-provider-app-test";

    private const string MicrosoftAuthority = "https://login.microsoftonline.com/common/oauth2/v2.0";
    private const string FakeCode = "connection-check";

    private static readonly DriveProviderConnectionCheck Succeeded = new(DriveProviderConnectionOutcome.Succeeded);
    private static readonly DriveProviderConnectionCheck Unreachable = new(DriveProviderConnectionOutcome.Unreachable);

    public async Task<DriveProviderConnectionCheck> TestAsync(
        string provider,
        string clientId,
        string clientSecret,
        CancellationToken ct
    )
    {
        try
        {
            return provider switch
            {
                CloudProviderIds.GoogleDrive => await TestGoogleAsync(clientId, clientSecret, ct),
                CloudProviderIds.OneDrive => await TestMicrosoftAsync(clientId, clientSecret, ct),
                _ => await TestDropboxAsync(clientId, clientSecret, ct),
            };
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException
                || (ex is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            logger.LogWarning("App check with {Provider} failed: {Failure}", provider, ex.GetType().Name);
            return Unreachable;
        }
    }

    // Con la app buena Google llega a revisar el código falso (invalid_grant); con una mala corta antes.
    private async Task<DriveProviderConnectionCheck> TestGoogleAsync(
        string clientId,
        string clientSecret,
        CancellationToken ct
    )
    {
        var error = await PostAsync(
            "https://oauth2.googleapis.com/token",
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["code"] = FakeCode,
                ["redirect_uri"] = google.Value.RedirectUri,
                ["grant_type"] = "authorization_code",
            },
            ct
        );
        return error?.Error switch
        {
            "invalid_grant" => Succeeded,
            "invalid_client" => Rejected(
                error.ErrorDescription?.Contains("not found", StringComparison.OrdinalIgnoreCase) == true
                    ? DriveProviderAppFields.ClientId
                    : DriveProviderAppFields.ClientSecret
            ),
            "unauthorized_client" => Rejected(DriveProviderAppFields.ClientId),
            _ => Unreachable,
        };
    }

    // Microsoft valida la app y el secreto por separado: el código de dispositivo delata una app que no existe y las
    // credenciales de la app, un secreto malo.
    private async Task<DriveProviderConnectionCheck> TestMicrosoftAsync(
        string clientId,
        string clientSecret,
        CancellationToken ct
    )
    {
        var identity = await PostAsync(
            MicrosoftAuthority + "/devicecode",
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["scope"] = "https://graph.microsoft.com/User.Read",
            },
            ct
        );
        if (
            identity?.ErrorDescription is { } description
            && new[] { "AADSTS700016:", "AADSTS50059:", "AADSTS700038:" }.Any(code =>
                description.StartsWith(code, StringComparison.Ordinal)
            )
        )
            return Rejected(DriveProviderAppFields.ClientId);

        var secret = await PostAsync(
            MicrosoftAuthority + "/token",
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["scope"] = "https://graph.microsoft.com/.default",
                ["grant_type"] = "client_credentials",
            },
            ct
        );
        // Secreto malo o vencido. Que el directorio no permita esta petición no es un fallo.
        return secret?.Error == "invalid_client" ? Rejected(DriveProviderAppFields.ClientSecret) : Succeeded;
    }

    // Dropbox no dice cuál de los dos datos está mal.
    private async Task<DriveProviderConnectionCheck> TestDropboxAsync(
        string clientId,
        string clientSecret,
        CancellationToken ct
    )
    {
        var error = await PostAsync(
            "https://api.dropbox.com/oauth2/token",
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["code"] = FakeCode,
                ["grant_type"] = "authorization_code",
            },
            ct
        );
        if (error?.Error == "invalid_grant")
            return Succeeded;
        return error?.Error?.StartsWith("invalid_client", StringComparison.Ordinal) == true
            ? Rejected(null)
            : Unreachable;
    }

    /// <summary>null = el proveedor aceptó la petición.</summary>
    private async Task<ProviderError?> PostAsync(string url, Dictionary<string, string> form, CancellationToken ct)
    {
        using var response = await clients.CreateClient(ClientName).PostAsync(url, new FormUrlEncodedContent(form), ct);
        if (response.IsSuccessStatusCode)
            return null;
        if ((int)response.StatusCode is 429 or >= 500)
            throw new HttpRequestException("The provider is not available.");
        return await response.Content.ReadFromJsonAsync<ProviderError>(ct) ?? throw new JsonException();
    }

    private static DriveProviderConnectionCheck Rejected(string? field) =>
        new(DriveProviderConnectionOutcome.Rejected, field);

    private sealed record ProviderError(
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("error_description")] string? ErrorDescription
    );
}

/// <summary>Las direcciones de retorno salen de la configuración del servicio.</summary>
public sealed class DriveProviderUrlReader(
    IOptions<GoogleDriveOptions> google,
    IOptions<OneDriveOptions> oneDrive,
    IOptions<DropboxOptions> dropbox
) : IDriveProviderUrlReader
{
    public IReadOnlyList<string> RedirectsFor(string provider)
    {
        var url = provider switch
        {
            CloudProviderIds.GoogleDrive => google.Value.RedirectUri,
            CloudProviderIds.OneDrive => oneDrive.Value.RedirectUri,
            CloudProviderIds.Dropbox => dropbox.Value.RedirectUri,
            _ => string.Empty,
        };
        return string.IsNullOrWhiteSpace(url) ? [] : [url];
    }
}
