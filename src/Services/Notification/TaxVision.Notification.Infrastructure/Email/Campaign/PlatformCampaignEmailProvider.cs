using BuildingBlocks.Infrastructure.Email;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Email.Sending.Campaign;
using TaxVision.Notification.Infrastructure.Email.Accounts;

namespace TaxVision.Notification.Infrastructure.Email.Campaign;

/// <summary>
/// Elige el adapter con la configuración vigente en cada envío: un cambio en la consola vale sin reiniciar. Sumar un
/// proveedor = su adapter + un caso aquí.
/// </summary>
public sealed class PlatformCampaignEmailProvider(
    ICampaignEmailSettings settings,
    ICampaignEmailThrottle throttle,
    IHttpClientFactory clients,
    ILoggerFactory loggers
) : ICampaignEmailProvider
{
    public string Code { get; private set; } = "smtp2go";

    public async Task<CampaignEmailSendResult> SendAsync(CampaignEmailMessage message, CancellationToken ct = default)
    {
        // CA-11: los enlaces con token no pasan por el rastreo de clics del proveedor.
        message = message with
        {
            HtmlBody = TokenLinkTracking.MarkTokenLinks(message.HtmlBody),
        };
        var options = await settings.CurrentAsync(ct);
        Code = options.Provider;
        if (!IsKnown(options))
            throw new InvalidOperationException(
                $"CampaignEmail:Provider '{options.Provider}' no tiene adapter registrado."
            );

        if (UsesApi(options))
            return await new Smtp2GoApiCampaignEmailProvider(
                clients.CreateClient(Smtp2GoApiCampaignEmailProvider.ClientName),
                options,
                throttle,
                loggers.CreateLogger<Smtp2GoApiCampaignEmailProvider>()
            ).SendAsync(message, ct);

        return await new SmtpCampaignEmailProvider(
            options,
            throttle,
            loggers.CreateLogger<SmtpCampaignEmailProvider>()
        ).SendAsync(message, ct);
    }

    internal static bool UsesApi(CampaignEmailOptions options) =>
        options.Provider?.Trim().ToLowerInvariant() is "smtp2go-api" or "api";

    internal static bool IsKnown(CampaignEmailOptions options) =>
        UsesApi(options) || options.Provider?.Trim().ToLowerInvariant() is "smtp2go" or "smtp" or "" or null;
}
