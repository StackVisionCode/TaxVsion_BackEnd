using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Connectors.Application.Platform.Providers;
using TaxVision.Connectors.Domain.Providers;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Infrastructure.Providers.OAuth;

namespace TaxVision.Connectors.Infrastructure.Providers.Platform;

/// <summary>
/// Comprueba la app sin tocar ningún buzón: pide un token con datos falsos y mira qué rechaza el proveedor. Nunca
/// registra la respuesta.
/// </summary>
public sealed class MailProviderAppTester(
    IHttpClientFactory clients,
    IOptions<GoogleOAuthOptions> google,
    IOptions<MicrosoftOAuthOptions> microsoft,
    ILogger<MailProviderAppTester> logger
) : IMailProviderAppTester
{
    public const string ClientName = "mail-provider-app-test";

    private const string DeviceCodeEndpointTemplate = "https://login.microsoftonline.com/{0}/oauth2/v2.0/devicecode";

    private static readonly MailProviderConnectionCheck Succeeded = new(MailProviderConnectionOutcome.Succeeded);

    public async Task<MailProviderConnectionCheck> TestAsync(
        ProviderCode provider,
        string clientId,
        string clientSecret,
        string? directoryId,
        CancellationToken ct
    )
    {
        try
        {
            return provider == ProviderCode.Gmail
                ? await TestGoogleAsync(clientId, clientSecret, ct)
                : await TestMicrosoftAsync(
                    clientId,
                    clientSecret,
                    directoryId ?? MailProviderAppFields.DefaultDirectory,
                    ct
                );
        }
        catch (Exception ex)
            when (ex is HttpRequestException or JsonException or UriFormatException
                || (ex is OperationCanceledException && !ct.IsCancellationRequested)
            )
        {
            logger.LogWarning("App check with {Provider} failed: {Failure}", provider, ex.GetType().Name);
            return new MailProviderConnectionCheck(MailProviderConnectionOutcome.Unreachable);
        }
    }

    // Con la app buena Google llega a revisar el código falso (invalid_grant); con una mala corta antes.
    private async Task<MailProviderConnectionCheck> TestGoogleAsync(
        string clientId,
        string clientSecret,
        CancellationToken ct
    )
    {
        var error = await PostAsync(
            google.Value.TokenEndpoint,
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["code"] = "connection-check",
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
                    ? MailProviderAppFields.ClientId
                    : MailProviderAppFields.ClientSecret
            ),
            "unauthorized_client" => Rejected(MailProviderAppFields.ClientId),
            _ => new MailProviderConnectionCheck(MailProviderConnectionOutcome.Unreachable),
        };
    }

    // Microsoft valida la app y el secreto por separado: la petición de código de dispositivo delata una app que no
    // existe, y la de credenciales de la app, un secreto malo.
    private async Task<MailProviderConnectionCheck> TestMicrosoftAsync(
        string clientId,
        string clientSecret,
        string directoryId,
        CancellationToken ct
    )
    {
        var directory = Uri.EscapeDataString(directoryId);
        var identity = await PostAsync(
            string.Format(DeviceCodeEndpointTemplate, directory),
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["scope"] = "https://graph.microsoft.com/User.Read",
            },
            ct
        );
        if (Has(identity, "AADSTS90002", "AADSTS900023"))
            return Rejected(MailProviderAppFields.DirectoryId);
        if (Has(identity, "AADSTS700016", "AADSTS50059", "AADSTS700038"))
            return Rejected(MailProviderAppFields.ClientId);

        var secret = await PostAsync(
            string.Format(microsoft.Value.TokenEndpointTemplate, directory),
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["scope"] = "https://graph.microsoft.com/.default",
                ["grant_type"] = "client_credentials",
            },
            ct
        );
        // AADSTS7000215 secreto malo, AADSTS7000222 vencido. Que el directorio no permita esta petición no es un fallo.
        return secret?.Error == "invalid_client" ? Rejected(MailProviderAppFields.ClientSecret) : Succeeded;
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

    private static bool Has(ProviderError? error, params string[] codes) =>
        error?.ErrorDescription is { } description
        && codes.Any(code => description.StartsWith(code + ":", StringComparison.Ordinal));

    private static MailProviderConnectionCheck Rejected(string field) =>
        new(MailProviderConnectionOutcome.Rejected, field);

    private sealed record ProviderError(
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("error_description")] string? ErrorDescription
    );
}
